using System.IO;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Infra.Diagnostics;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed partial class SettingsViewModel
{
    [ObservableProperty] private bool _isStorageBusy;
    [ObservableProperty] private string? _storageMessage;

    public bool HistoryEnabled
    {
        get => _shell.Preferences.PortfolioHistoryEnabled;
        set => _shell.SetHistoryEnabled(value);
    }

    public string WalletPath => _shell.Portfolio.Services.Wallet.DatabasePath;
    public string Version => typeof(SettingsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
        ?.InformationalVersion.Split('+')[0] ?? typeof(SettingsViewModel).Assembly.GetName().Version?.ToString() ?? "—";

    [RelayCommand]
    private Task OpenStorageAsync() => RunStorageAsync(DiagnosticEvent.WalletRead, () =>
    {
        _shell.Dialogs.OpenFolder(Path.GetDirectoryName(WalletPath)!);
        return Task.CompletedTask;
    });

    [RelayCommand]
    private Task ClearHistoryAsync() => RunStorageAsync(DiagnosticEvent.HistoryWrite, async () =>
    {
        if (!_shell.Dialogs.Confirm("HistoryClear", _shell.Texts["HistoryHeading"], "HistoryClearNotice",
            "HistoryClearAction", "HistoryClearDialog"))
            return;
        await _shell.Portfolio.RunWalletOperationAsync(() => _shell.Portfolio.Services.History.Clear(authorized: true),
            reload: false, invalidateRefresh: true);
        _shell.NotifyHistoryChanged();
        StorageMessage = _shell.Texts["HistoryCleared"];
    });

    [RelayCommand]
    private Task CreateBackupAsync() => RunStorageAsync(DiagnosticEvent.Backup, async () =>
    {
        if (_shell.Dialogs.ChooseBackupDestination() is not { } destination)
            return;
        var overwrite = File.Exists(destination);
        if (overwrite && !_shell.Dialogs.Confirm("PositionOverwriteTitle", Path.GetFileName(destination),
            "BackupOverwriteNotice", "PositionOverwriteAction", "BackupOverwriteDialog"))
            return;

        await _shell.Portfolio.RunWalletOperationAsync(() => _shell.Portfolio.Services.Wallet.CreateBackup(destination, overwrite),
            reload: false, invalidateRefresh: false);
        StorageMessage = _shell.Texts["BackupCreated"];
    });

    [RelayCommand]
    private Task RestoreBackupAsync() => RunStorageAsync(DiagnosticEvent.Restore, async () =>
    {
        if (_shell.Dialogs.ChooseBackupSource() is not { } source)
            return;
        var services = _shell.Portfolio.Services;
        await Task.Run(() => services.Wallet.ValidateBackup(source), services.ShutdownToken);
        services.ShutdownToken.ThrowIfCancellationRequested();
        if (!_shell.Dialogs.Confirm("BackupRestore", Path.GetFileName(source), "BackupRestoreNotice",
            "BackupRestoreAction", "BackupRestoreDialog"))
            return;

        var restored = false;
        try
        {
            await _shell.Portfolio.RunWalletOperationAsync(() =>
            {
                services.Wallet.RestoreBackup(source);
                restored = true;
            }, reload: true, invalidateRefresh: true, resetSnapshot: true);
        }
        finally
        {
            if (restored && !services.ShutdownToken.IsCancellationRequested)
                _shell.NotifyWalletRestored();
        }
        StorageMessage = _shell.Texts["BackupRestored"];
    });

    private async Task RunStorageAsync(DiagnosticEvent operation, Func<Task> execute)
    {
        var services = _shell.Portfolio.Services;
        if (IsStorageBusy || services.ShutdownToken.IsCancellationRequested)
            return;
        IsStorageBusy = true;
        StorageMessage = null;
        try { await execute(); }
        catch (OperationCanceledException) when (services.ShutdownToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!services.ShutdownToken.IsCancellationRequested)
            {
                var failure = CryptoInvestmentManagement.Services.Diagnostics.OperationFailure.FromException(error);
                services.Diagnostics.TryWrite(operation, error, reason: (int)failure.Kind);
                StorageMessage = _shell.Texts.Describe(error is WalletOperationBusyException
                    ? CryptoInvestmentManagement.Services.Diagnostics.OperationError.Busy : failure.Kind);
            }
        }
        finally { IsStorageBusy = false; }
    }
}
