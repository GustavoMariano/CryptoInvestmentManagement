using System.IO;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Services.Diagnostics;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed partial class SettingsViewModel
{
    [ObservableProperty] private bool _isStorageBusy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasStorageMessage))] private string? _storageMessage;
    [ObservableProperty] private string? _backupFileName;
    private string? _storageMessageKey;
    private OperationError? _storageError;

    public bool HasStorageMessage => StorageMessage is not null;
    public bool IsStorageError => _storageError.HasValue;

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
        SetStorageMessage("HistoryCleared");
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
        BackupFileName = Path.GetFileName(destination);
        SetStorageMessage("BackupCreated");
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
        SetStorageMessage("BackupRestored");
    });

    private async Task RunStorageAsync(DiagnosticEvent operation, Func<Task> execute)
    {
        var services = _shell.Portfolio.Services;
        if (IsStorageBusy || services.ShutdownToken.IsCancellationRequested)
            return;
        IsStorageBusy = true;
        BackupFileName = null;
        SetStorageMessage(null);
        try { await execute(); }
        catch (OperationCanceledException) when (services.ShutdownToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!services.ShutdownToken.IsCancellationRequested)
            {
                var failure = OperationFailure.FromException(error);
                services.Diagnostics.TryWrite(operation, error, reason: (int)failure.Kind);
                SetStorageMessage(null, error is WalletOperationBusyException ? OperationError.Busy : failure.Kind);
            }
        }
        finally { IsStorageBusy = false; }
    }

    private void SetStorageMessage(string? key, OperationError? error = null)
    {
        _storageMessageKey = key;
        _storageError = error;
        UpdateStorageMessage();
        OnPropertyChanged(nameof(IsStorageError));
    }

    private void UpdateStorageMessage() => StorageMessage = _storageError is { } error
        ? _shell.Texts.Describe(error) : _storageMessageKey is { } key ? _shell.Texts[key] : null;
}
