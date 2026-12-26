using System.Globalization;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Mobile.Services;

internal enum ExportFormat { Csv, Xlsx }

internal sealed record RestoreCandidate(TransferArtifact File, string Name, WalletBackupInfo Info, bool Legacy) : IDisposable
{
    public void Dispose() => File.Dispose();
}

internal sealed record LocalDataReset(bool Applied, bool Complete);

internal sealed partial class MobileServices
{
    public MobileDataFiles DataFiles { get; }
    public async Task<T> ReadLocalAsync<T>(Func<T> read, CancellationToken cancellation = default)
    {
        await _exclusive.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await _local.WaitAsync(cancellation).ConfigureAwait(false);
            try { return read(); }
            finally { _local.Release(); }
        }
        finally { _exclusive.Release(); }
    }

    public Task<LocalSettings> UpdatePreferencesAsync(Func<LocalSettings, LocalSettings> change) =>
        ReadLocalAsync(() =>
        {
            var previous = Settings.Load().Settings;
            var next = Settings.Update(change);
            if (previous.AutoRefreshEnabled != next.AutoRefreshEnabled || previous.AutoRefreshMinutes != next.AutoRefreshMinutes)
            {
                if (!next.AutoRefreshEnabled && _automaticRefresh)
                    _refresh?.Cancel();
                if (_scheduleChanged.CurrentCount == 0)
                    _scheduleChanged.Release();
            }
            return next;
        });

    public Task<TransferArtifact> ExportAsync(PortfolioSnapshot snapshot, ExportFormat format) =>
        ReadLocalAsync(() => Generate("Portfolio", format == ExportFormat.Csv ? "csv" : "xlsx",
            path => Exporter.Export(path, snapshot)));

    public Task<TransferArtifact> CreateBackupAsync() =>
        ReadLocalAsync(() => Generate("Backup", "db", Wallet.CreateBackup));

    private TransferArtifact Generate(string kind, string extension, Action<string> write)
    {
        TryPruneTransfers();
        var artifact = DataFiles.Create(FileName(kind, extension));
        try
        {
            write(artifact.Path);
            return artifact;
        }
        catch
        {
            TryDispose(artifact);
            throw;
        }
    }

    public async Task<RestoreCandidate> StageRestoreAsync(string displayName, Func<Task<Stream>> open, bool legacy,
        CancellationToken cancellation = default)
    {
        var incoming = await ReadLocalAsync(() => DataFiles.Create("incoming.db"), cancellation).ConfigureAwait(false);
        try
        {
            await using (var input = await open().ConfigureAwait(false))
            {
                var header = new byte[16];
                if (await input.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellation).ConfigureAwait(false) != header.Length ||
                    !header.AsSpan().SequenceEqual("SQLite format 3\0"u8))
                    throw new InvalidDataException("The selected document is not a SQLite wallet.");

                await using var output = new FileStream(incoming.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 81920, useAsync: true);
                await output.WriteAsync(header, cancellation).ConfigureAwait(false);
                await input.CopyToAsync(output, cancellation).ConfigureAwait(false);
                await output.FlushAsync(cancellation).ConfigureAwait(false);
            }
            cancellation.ThrowIfCancellationRequested();
            var validatedPath = incoming.Path;
            if (legacy)
            {
                validatedPath = Path.Combine(incoming.Directory, "converted.db");
                new WalletDatabase(validatedPath).ImportLegacy(incoming.Path);
                // Transfer the lease to the converted wallet in the same private directory.
                File.Move(validatedPath, incoming.Path, overwrite: true);
                validatedPath = incoming.Path;
            }
            var details = Wallet.InspectBackup(validatedPath);
            var safeName = new string(Path.GetFileName(displayName.Replace('\\', '/')).Where(character => !char.IsControl(character))
                .Take(160).ToArray());
            return new RestoreCandidate(incoming, safeName, details, legacy);
        }
        catch
        {
            TryDispose(incoming);
            throw;
        }
    }

    public Task<bool> RestoreAsync(RestoreCandidate candidate, bool authorized)
    {
        RequireAuthorization(authorized);
        return RunMaintenanceAsync(() =>
        {
            Wallet.ValidateBackup(candidate.File.Path);
            if (Wallet.Exists)
            {
                Directory.CreateDirectory(Storage.RecoveryBackups);
                var previous = Path.Combine(Storage.RecoveryBackups, FileName("Before-Restore", "db"));
                Wallet.CreateBackup(previous);
            }
            Wallet.RestoreBackup(candidate.File.Path);
            return ReloadConfirmed();
        });
    }

    public Task<int> ClearHistoryAsync(bool authorized)
    {
        RequireAuthorization(authorized);
        return RunMaintenanceAsync(() =>
        {
            var removed = History.Clear(authorized: true);
            PublishCurrent(_latest);
            return removed;
        });
    }

    public Task<LocalDataReset> ResetLocalDataAsync(bool authorized)
    {
        RequireAuthorization(authorized);
        return RunMaintenanceAsync(() =>
        {
            // Keep an incomplete erasure detached, so startup never opens a partially removed wallet.
            if (!TryFinishErasure())
                return new LocalDataReset(false, false);
            Storage.BeginErasure();
            var complete = TryFinishErasure();
            try
            {
                _prepareStorage(Storage);
                Wallet.InitializeNew();
                complete = ReloadConfirmed() && complete;
            }
            catch (Exception error)
            {
                Diagnostics.TryWrite(DiagnosticEvent.PrivateDataCleanup, error);
                PublishCurrent(null);
                complete = false;
            }

            if (_session is { } session && !session.Token.IsCancellationRequested)
                session.PublishSettings(new LocalSettings());
            return new LocalDataReset(true, complete);
        });
    }

    private bool ReloadConfirmed()
    {
        try
        {
            PublishCurrent(Portfolio.Load(recordHistory: false));
            return true;
        }
        catch (Exception error)
        {
            Diagnostics.TryWrite(DiagnosticEvent.WalletRead, error);
            PublishCurrent(null);
            return false;
        }
    }

    private void PublishCurrent(PortfolioSnapshot? snapshot)
    {
        _latest = snapshot;
        if (_session is { } session)
            SetLatest(session, snapshot);
    }

    private async Task<T> RunMaintenanceAsync<T>(Func<T> operation)
    {
        await _exclusive.WaitAsync().ConfigureAwait(false);
        try
        {
            Task? finishing;
            await _local.WaitAsync().ConfigureAwait(false);
            try
            {
                _maintenance = true;
                Interlocked.Increment(ref _publicationEpoch);
                finishing = _refreshFinished?.Task;
                _refresh?.Cancel();
            }
            finally { _local.Release(); }

            if (finishing is not null)
                await finishing.ConfigureAwait(false);

            await _local.WaitAsync().ConfigureAwait(false);
            try { return operation(); }
            finally
            {
                _maintenance = false;
                _local.Release();
            }
        }
        finally { _exclusive.Release(); }
    }

    private bool TryFinishErasure()
    {
        try { Storage.FinishErasure(); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Diagnostics.TryWrite(DiagnosticEvent.PrivateDataCleanup, error);
            return false;
        }
    }

    internal void TryDispose(IDisposable artifact)
    {
        try { artifact.Dispose(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Diagnostics.TryWrite(DiagnosticEvent.PrivateDataCleanup, error);
        }
    }

    private void TryPruneTransfers()
    {
        try { DataFiles.Prune(DateTimeOffset.UtcNow); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Diagnostics.TryWrite(DiagnosticEvent.PrivateDataCleanup, error);
        }
    }

    private static string FileName(string kind, string extension) =>
        $"CIM-{kind}-{DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}.{extension}";

    private static void RequireAuthorization(bool authorized)
    {
        if (!authorized)
            throw new UnauthorizedAccessException("Explicit authorization is required for this operation.");
    }
}
