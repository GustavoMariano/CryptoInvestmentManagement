using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Services.Diagnostics;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal sealed class DataManagementViewModel : ObservableObject
{
    private readonly MobilePreferences _preferences;
    private readonly PortfolioState _state;
    private readonly MobileServices _services;
    private readonly Func<Page> _page;
    private string? _message;
    private bool _busy;

    public DataManagementViewModel(MobilePreferences preferences, PortfolioState state, MobileServices services, Func<Page> page)
    {
        (_preferences, _state, _services, _page) = (preferences, state, services, page);
        ExportCommand = new AsyncRelayCommand(() => RunAsync(DiagnosticEvent.Export, ExportAsync), CanExport);
        BackupCommand = new AsyncRelayCommand(() => RunAsync(DiagnosticEvent.Backup, BackupAsync), CanExport);
        RestoreCommand = new AsyncRelayCommand(() => RunAsync(DiagnosticEvent.Restore, () => RestoreAsync(legacy: false)), CanManage);
        ImportLegacyCommand = new AsyncRelayCommand(() => RunAsync(DiagnosticEvent.Restore, () => RestoreAsync(legacy: true)), CanManage);
        ClearHistoryCommand = new AsyncRelayCommand(() => RunAsync(DiagnosticEvent.HistoryWrite, ClearAsync), CanExport);
        ResetCommand = new AsyncRelayCommand(() => RunAsync(DiagnosticEvent.PrivateDataCleanup, ResetAsync), CanManage);
        preferences.PropertyChanged += (_, _) => Update();
        state.PropertyChanged += (_, _) => Update();
    }

    public IAsyncRelayCommand ExportCommand { get; }
    public IAsyncRelayCommand BackupCommand { get; }
    public IAsyncRelayCommand RestoreCommand { get; }
    public IAsyncRelayCommand ImportLegacyCommand { get; }
    public IAsyncRelayCommand ClearHistoryCommand { get; }
    public IAsyncRelayCommand ResetCommand { get; }
    public string Heading => T("DataHeading");
    public string ExportLabel => T("DataExport");
    public string BackupLabel => T("DataBackup");
    public string RestoreLabel => T("DataRestore");
    public string LegacyLabel => T("DataLegacy");
    public string ClearHistoryLabel => T("HistoryClear");
    public string ResetLabel => T("DataReset");
    public string BackupNote => T("DataBackupNote");
    public string PrivacyHeading => T("DataPrivacy");
    public string PrivacyNote => T("DataPrivacyNote");
    public string? Status => _message is null ? null : T(_message);
    public bool HasStatus => _message is not null;
    public bool IsBusy => _busy;

    private string T(string key) => _preferences.Text(key);
    private bool CanManage() => !_busy && _preferences.IsReady && !_state.IsLoading;
    private bool CanExport() => CanManage() && _state.Snapshot is not null;

    private async Task RunAsync(DiagnosticEvent operation, Func<Task> action)
    {
        if (_busy)
            return;
        _busy = true;
        SetMessage(null);
        try { await action(); }
        catch (OperationCanceledException) { SetMessage("DataCanceled"); }
        catch (Exception error)
        {
            var kind = OperationFailure.FromException(error).Kind;
            await Task.Run(() => _services.Diagnostics.TryWrite(operation, error, (int)kind));
            SetMessage(operation == DiagnosticEvent.Restore ? "DataRestoreError"
                : operation == DiagnosticEvent.PrivateDataCleanup ? "DataResetError" : "DataOperationError");
        }
        finally
        {
            _busy = false;
            Update();
        }
    }

    private async Task ExportAsync()
    {
        var snapshot = _state.Snapshot;
        if (snapshot is null)
            return;
        const string xlsx = "Excel (.xlsx)";
        const string csv = "CSV (.csv)";
        var chosen = await _page().DisplayActionSheetAsync(T("DataExport"), T("PositionCancel"), null, xlsx, csv);
        if (chosen is not (xlsx or csv))
        {
            SetMessage("DataCanceled");
            return;
        }
        var format = chosen == xlsx ? ExportFormat.Xlsx : ExportFormat.Csv;
        await SendAsync(await Task.Run(() => _services.ExportAsync(snapshot, format)), "DataExport");
    }

    private async Task BackupAsync() =>
        await SendAsync(await Task.Run(_services.CreateBackupAsync), "DataBackup");

    private async Task SendAsync(TransferArtifact artifact, string title)
    {
        try
        {
            var delivered = await _services.DataFiles.SendAsync(artifact,
                (path, token) => PlatformDocuments.DeliverAsync(path, T(title), token));
            SetMessage(delivered switch
            {
                DocumentDelivery.Saved => "DataSaved", DocumentDelivery.Shared => "DataShared", _ => "DataCanceled"
            });
        }
        finally { await Task.Run(() => _services.TryDispose(artifact)); }
    }

    private async Task RestoreAsync(bool legacy)
    {
        var title = T(legacy ? "DataLegacy" : "DataRestore");
        var picked = await PlatformDocuments.PickAsync(title);
        if (picked is null)
        {
            SetMessage("DataCanceled");
            return;
        }
        var candidate = await Task.Run(() => _services.StageRestoreAsync(picked.Name, picked.OpenAsync, legacy));
        try
        {
            var info = candidate.Info;
            var description = string.Format(_preferences.Culture, T(legacy ? "DataLegacyPreview" : "DataBackupPreview"),
                candidate.Name, info.SchemaVersion, info.PositionCount, info.GoalCount, info.HistoryCount);
            if (!await _page().DisplayAlertAsync(title, description + Environment.NewLine + Environment.NewLine + T("DataReplaceWarning"),
                T("DataReplace"), T("PositionCancel")))
            {
                SetMessage("DataCanceled");
                return;
            }

            var loaded = await Task.Run(() => _services.RestoreAsync(candidate, authorized: true));
            SetMessage(loaded ? (legacy ? "DataLegacyDone" : "DataRestored") : "DataReloadError");
        }
        finally { await Task.Run(() => _services.TryDispose(candidate)); }
    }

    private async Task ClearAsync()
    {
        if (!await _page().DisplayAlertAsync(T("HistoryClear"), T("DataHistoryWarning"), T("HistoryClear"), T("PositionCancel")))
        {
            SetMessage("DataCanceled");
            return;
        }
        await Task.Run(() => _services.ClearHistoryAsync(authorized: true));
        SetMessage("HistoryCleared");
    }

    private async Task ResetAsync()
    {
        var backup = T("DataBackupFirst");
        var next = T("DataContinueErase");
        var chosen = await _page().DisplayActionSheetAsync(T("DataEraseWarning"), T("PositionCancel"), null, backup, next);
        if (chosen == backup)
        {
            await BackupAsync();
            return;
        }
        if (chosen != next || !await _page().DisplayAlertAsync(T("DataReset"), T("DataEraseConfirm"),
            T("DataErase"), T("PositionCancel")))
        {
            SetMessage("DataCanceled");
            return;
        }

        var result = await Task.Run(() => _services.ResetLocalDataAsync(authorized: true));
        if (result.Applied && _preferences.Settings != new LocalSettings())
            _preferences.Apply(new LocalSettings());
        SetMessage(result.Complete ? "DataErased" : "DataResetIncomplete");
    }

    private void SetMessage(string? key)
    {
        _message = key;
        Update();
    }

    private void Update()
    {
        ExportCommand.NotifyCanExecuteChanged();
        BackupCommand.NotifyCanExecuteChanged();
        RestoreCommand.NotifyCanExecuteChanged();
        ImportLegacyCommand.NotifyCanExecuteChanged();
        ClearHistoryCommand.NotifyCanExecuteChanged();
        ResetCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(string.Empty);
    }
}
