using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Services.Diagnostics;
using CryptoInvestmentManagement.Services.Import;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.ImportPresentation;

public interface IImportTexts
{
    CultureInfo Culture { get; }
    string this[string key] { get; }
    string Describe(OperationError error);
}

public sealed partial class ImportWizardViewModel : ObservableObject
{
    private readonly ImportService _service;
    private readonly IImportTexts _texts;
    private readonly Func<string?> _choose;
    private readonly Func<string, Stream> _open;
    private readonly Func<PortfolioSnapshot> _reload;
    private readonly Func<PreparedImport, CancellationToken, Task<ImportCommitResult>> _apply;
    private readonly CancellationToken _lifetime;
    private readonly Func<CancellationToken>? _foreground;
    private readonly Func<CancellationToken, Task<CancellationToken>>? _waitForForeground;
    private CancellationTokenSource? _operation;
    private bool _hasCommitted;

    public ImportWizardViewModel(ImportService service, IImportTexts texts, Func<string?> choose,
        Func<PortfolioSnapshot> reload, CancellationToken lifetime = default, Func<string, Stream>? open = null,
        Func<PreparedImport, CancellationToken, Task<ImportCommitResult>>? apply = null,
        Func<CancellationToken>? foreground = null, Func<CancellationToken, Task<CancellationToken>>? waitForForeground = null)
    {
        _service = service;
        _texts = texts;
        _choose = choose;
        _reload = reload;
        _lifetime = lifetime;
        _apply = apply ?? ((source, token) => Task.FromResult(service.ApplyAutomatically(source, token)));
        _foreground = foreground;
        _waitForForeground = waitForForeground;
        _open = open ?? (path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192,
            FileOptions.Asynchronous | FileOptions.SequentialScan));
    }

    [ObservableProperty] public partial string? Path { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string? Notice { get; set; }
    [ObservableProperty] public partial ImportCommitResult? CommitResult { get; set; }
    [ObservableProperty] public partial PortfolioSnapshot? ReloadedSnapshot { get; set; }

    public string FileName => System.IO.Path.GetFileName(Path) ?? _texts["ImportNoFile"];
    public bool IsIdle => !IsBusy;
    public bool Committed => _hasCommitted;
    public bool CanRetryReload => Committed && ReloadedSnapshot is null && !IsBusy;
    public string? BackupPath => CommitResult?.BackupPath;
    public bool HasBackup => BackupPath is not null;
    public IReadOnlyList<string> Summary => CommitResult?.Counts is { } counts
        ? [
            Line("ImportSummaryAdded", counts.Added), Line("ImportSummaryUpdated", counts.Updated),
            Line("ImportSummaryRemoved", counts.Removed), Line("ImportSummaryConsolidated", counts.Consolidated),
            Line("ImportSummaryPreserved", counts.Preserved), Line("ImportSummaryUnknownCost", counts.UnknownCost),
            Line("ImportSummaryUnknownQuantity", counts.UnknownQuantity),
            .. counts.EstimatedCost > 0
                ? new[] { Line("ImportSummaryEstimatedCost", counts.EstimatedCost) }
                : Array.Empty<string>()
        ] : [];

    private string Line(string key, int count) => string.Format(_texts.Culture, _texts[key], count);

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ChooseFileAsync()
    {
        try
        {
            if (_choose() is { } file)
                await ImportDocumentAsync(file, () => Task.FromResult(_open(file)));
        }
        catch (Exception error) { ReportError(error); }
    }

    public Task ImportDocumentAsync(string name, Func<Task<Stream>> open) => RunAsync(async token =>
    {
        Path = name;
        CommitResult = null;
        Notice = _texts["ImportProcessing"];
        var result = await Task.Run(async () =>
        {
            PreparedImport source;
            await using (var input = await open().ConfigureAwait(false))
                source = await _service.PrepareMarketExportAsync(input, name, token).ConfigureAwait(false);
            return await _apply(source, token).ConfigureAwait(false);
        }, token);
        if (result.Committed)
            ReloadedSnapshot = result.Portfolio;
        CommitResult = result;
        Notice = result.SourceIssue is { } issue ? _texts[$"ImportCsv{issue}"]
            : result.Rejection is { } rejection ? _texts[$"ImportApproval{rejection}"] : _texts[$"ImportResult{result.Status}"];
    }, waitForForeground: true);

    [RelayCommand(CanExecute = nameof(CanRetryReload))]
    private Task RetryReloadAsync() => RunAsync(async token =>
    {
        ReloadedSnapshot = await Task.Run(_reload, token);
        Notice = _texts["ImportReloaded"];
    });

    [RelayCommand]
    public void Cancel() => _operation?.Cancel();

    private async Task RunAsync(Func<CancellationToken, Task> action, bool waitForForeground = false)
    {
        if (IsBusy)
            return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        var foreground = default(CancellationToken);
        _operation = cancellation;
        IsBusy = true;
        Notice = null;
        try
        {
            foreground = waitForForeground && _waitForForeground is { } wait
                ? await wait(cancellation.Token) : _foreground?.Invoke() ?? default;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token, foreground);
            linked.Token.ThrowIfCancellationRequested();
            await action(linked.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested || foreground.IsCancellationRequested)
        { Notice = _texts["ImportResultCancelled"]; }
        catch (Exception error) { ReportError(error); }
        finally
        {
            _operation = null;
            IsBusy = false;
        }
    }

    private void ReportError(Exception error) => Notice = error is FormatException
        ? _texts["ImportInvalidData"] : _texts.Describe(OperationFailure.FromException(error).Kind);

    partial void OnPathChanged(string? value) => OnPropertyChanged(nameof(FileName));
    partial void OnReloadedSnapshotChanged(PortfolioSnapshot? value) => UpdateReload();

    partial void OnCommitResultChanged(ImportCommitResult? value)
    {
        _hasCommitted |= value?.Committed == true;
        OnPropertyChanged(nameof(Committed));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(BackupPath));
        OnPropertyChanged(nameof(HasBackup));
        UpdateReload();
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsIdle));
        ChooseFileCommand.NotifyCanExecuteChanged();
        UpdateReload();
    }

    private void UpdateReload()
    {
        OnPropertyChanged(nameof(CanRetryReload));
        RetryReloadCommand.NotifyCanExecuteChanged();
    }
}
