using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Services.Import;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Mobile.Services;

internal sealed partial class MobileServices
{
    private TaskCompletionSource<CancellationToken> _importForegroundReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task<CancellationToken> WaitForImportForegroundAsync(CancellationToken token)
    {
        // Android can deliver a document before the resumed session finishes opening the local wallet.
        var ready = Volatile.Read(ref _importForegroundReady);
        var foreground = ImportForeground;
        return foreground.IsCancellationRequested ? ready.Task.WaitAsync(token) : Task.FromResult(foreground);
    }

    private void SignalImportForeground(CancellationToken token)
    {
        var ready = Interlocked.Exchange(ref _importForegroundReady, new(TaskCreationOptions.RunContinuationsAsynchronously));
        ready.TrySetResult(token);
    }

    public Task<ImportCommitResult> ApplyImportAsync(ImportApproval approval, CancellationToken token) =>
        RunImportAsync(active => Import.Apply(approval, active), token);

    public async Task<ImportCommitResult> ApplyAutomaticImportAsync(PreparedImport source, CancellationToken token)
    {
        var result = await RunImportAsync(active => Import.ApplyAutomatically(source, active), token).ConfigureAwait(false);
        if (!token.IsCancellationRequested && result.Status is ImportCommitStatus.Applied or ImportCommitStatus.NoChanges)
            await RefreshAsync(automatic: false, recordHistory: false, caller: token).ConfigureAwait(false);
        return result;
    }

    private Task<ImportCommitResult> RunImportAsync(Func<CancellationToken, ImportCommitResult> import, CancellationToken token)
    {
        var foreground = ImportForeground;
        return RunMaintenanceAsync(() =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, foreground);
            var result = import(linked.Token);
            if (result.Committed)
            {
                _loadImportLocally = result.Portfolio is null || foreground.IsCancellationRequested;
                PublishCurrent(result.Portfolio);
            }
            return result;
        });
    }

    public Task<PortfolioSnapshot> ReloadImportedAsync() => RunMaintenanceAsync(() =>
    {
        ImportForeground.ThrowIfCancellationRequested();
        var snapshot = Portfolio.Load(recordHistory: false);
        _loadImportLocally = false;
        PublishCurrent(snapshot);
        return snapshot;
    });

    public Task<AssetQuoteSettings> WriteAssetQuoteAsync(Func<AssetQuoteSettings> write)
    {
        var token = ImportForeground;
        return RunMaintenanceAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            var settings = write();
            _loadImportLocally = !ReloadConfirmed();
            return settings;
        });
    }
}
