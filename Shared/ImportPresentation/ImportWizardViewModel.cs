using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Infra.Storage;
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

public enum ImportStep { Source, Review, Confirm, Result }
public sealed record ImportOption<T>(T Value, string Label);

public sealed partial class ImportWizardViewModel : ObservableObject
{
    private readonly ImportService _service;
    private readonly IImportTexts _texts;
    private readonly Func<string?> _choose;
    private readonly Func<string, Stream> _open;
    private readonly Func<PortfolioSnapshot> _reload;
    private readonly Func<ImportApproval, PositionReconstructionEvidence, IReadOnlyDictionary<int, BinanceMovementReference>?,
        CancellationToken, ImportCommitResult> _apply;
    private readonly CancellationToken _lifetime;
    private readonly Func<CancellationToken>? _foreground;
    private CancellationTokenSource? _operation;
    private PreparedImport? _prepared;
    private Func<Task<Stream>>? _documentOpen;
    private PositionReconstructionEvidence? _evidence;
    private IReadOnlyDictionary<int, BinanceMovementReference>? _references;

    public ImportWizardViewModel(ImportService service, IImportTexts texts, Func<string?> choose,
        Func<PortfolioSnapshot> reload, CancellationToken lifetime = default, Func<string, Stream>? open = null,
        Func<ImportApproval, PositionReconstructionEvidence, IReadOnlyDictionary<int, BinanceMovementReference>?,
            CancellationToken, ImportCommitResult>? apply = null, Func<CancellationToken>? foreground = null)
    {
        _service = service;
        _texts = texts;
        _choose = choose;
        _reload = reload;
        _apply = apply ?? service.Apply;
        _lifetime = lifetime;
        _foreground = foreground;
        _open = open ?? (path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192,
            FileOptions.Asynchronous | FileOptions.SequentialScan));
        Fields = new();
        Coverages = Enum.GetValues<BinanceCsvCoverage>().Where(value => value != BinanceCsvCoverage.Unspecified)
            .Select(value => new ImportOption<BinanceCsvCoverage>(value, texts[$"ImportCoverage{value}"])).ToArray();
    }

    public ImportEvidenceFields Fields { get; }
    public IReadOnlyList<ImportOption<BinanceCsvCoverage>> Coverages { get; }
    public IReadOnlyList<ImportOption<HistoricalTradeSide?>> TradeSides =>
    [
        new(null, _texts["ImportP2PUnspecified"]), new(HistoricalTradeSide.Purchase, _texts["ImportP2PPurchase"]),
        new(HistoricalTradeSide.Sale, _texts["ImportP2PSale"])
    ];
    public IEnumerable<TimeZoneInfo> TimeZones { get; } = TimeZoneInfo.GetSystemTimeZones();
    public string? Path { get; private set; }
    public string FileName => System.IO.Path.GetFileName(Path) ?? _texts["ImportNoFile"];
    public IReadOnlyList<ImportRecordDisplay> EvidenceRecords => _records;
    private IReadOnlyList<ImportRecordDisplay> _records = [];
    public ImportCommitResult? CommitResult { get; private set; }
    public PortfolioSnapshot? ReloadedSnapshot { get; private set; }
    public bool Committed => CommitResult?.Batch is not null;
    public bool CanRetryReload => Committed && ReloadedSnapshot is null && !IsBusy;
    public bool IsIdle => !IsBusy;
    public string? BackupPath => CommitResult?.BackupPath;
    public string? BatchId => CommitResult?.Batch?.Id.ToString("D");

    [ObservableProperty] public partial TimeZoneInfo? Zone { get; set; }
    [ObservableProperty] public partial ImportOption<BinanceCsvCoverage>? Coverage { get; set; }
    [ObservableProperty] public partial string StartText { get; set; } = "";
    [ObservableProperty] public partial string EndText { get; set; } = "";
    [ObservableProperty] public partial ImportStep Step { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial bool Confirmed { get; set; }
    [ObservableProperty] public partial bool RemovalsConfirmed { get; set; }
    [ObservableProperty] public partial string? Notice { get; set; }
    [ObservableProperty] public partial ImportReviewRow? SelectedAsset { get; set; }
    [ObservableProperty] public partial ImportOption<Guid?>? Correction { get; set; }
    [ObservableProperty] public partial IReadOnlyList<ImportOption<Guid?>> Corrections { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ImportReviewRow> Rows { get; set; } = [];
    [ObservableProperty] public partial ImportPlan? Plan { get; set; }

    public bool IsSource => Step == ImportStep.Source;
    public bool IsReview => Step == ImportStep.Review;
    public bool IsConfirm => Step == ImportStep.Confirm;
    public bool IsResult => Step == ImportStep.Result;
    public string StageTitle => _texts[$"ImportStep{Step}"];
    public bool CanBack => !IsBusy && !Committed && Step != ImportStep.Source;
    public IReadOnlyList<ImportReviewRow> SelectedChanges => Rows.Where(row => row.Plan.Selected).ToArray();
    public IReadOnlyList<int> RemovalIds => Plan?.Assets.Where(asset => asset.Selected && asset.RequiresSeparateRemovalConfirmation)
        .SelectMany(asset => asset.RemovedPositionIds).ToArray() ?? [];
    public bool HasRemovals => RemovalIds.Count > 0;
    public string RemovalText => string.Join(", ", RemovalIds.Select(id => $"#{id}"));
    public string Diagnostics => Plan is null ? "" : string.Join(Environment.NewLine, Plan.BatchDiagnostics.Select(row =>
        $"{_texts["ImportRecord"]} {row.RecordNumber} · {_texts["ImportLine"]} {row.StartLine} · {_texts[$"ImportCsv{row.Issue}"]}"));

    [RelayCommand]
    private void ChooseFile()
    {
        if (IsBusy || !IsSource)
            return;
        try
        {
            if (_choose() is not { } file)
                return;
            SelectDocument(file, () => Task.FromResult(_open(file)));
        }
        catch (Exception error) { ShowError(error); }
    }

    public void SelectDocument(string name, Func<Task<Stream>> open)
    {
        if (IsBusy || !IsSource)
            return;
        if (Path != name || _documentOpen is not null)
        {
            Fields.Openings.Clear();
            Fields.History.Clear();
            Fields.References.Clear();
            Rows = [];
            Correction = null;
        }
        _documentOpen = open;
        Path = name;
        Notice = null;
        OnPropertyChanged(nameof(FileName));
    }

    [RelayCommand]
    private Task AnalyzeAsync() => RunAsync(async token =>
    {
        if (!IsSource || _documentOpen is not { } open || Zone is not { } zone || Coverage is not { } coverage)
            throw new FormatException();
        var start = ParseDate(StartText, zone);
        var end = ParseDate(EndText, zone);
        if (end < start)
            throw new FormatException();
        var interval = new BinanceCsvContext(zone, start, end, coverage.Value);
        var (evidence, refs) = Fields.Read(start);
        var (prepared, batches) = await Task.Run(async () =>
        {
            await using var stream = await open().ConfigureAwait(false);
            var input = await _service.PrepareAsync(stream, interval, evidence, refs, token);
            return (input, _service.ReadBatches(token));
        }, token);
        token.ThrowIfCancellationRequested();
        _prepared = prepared;
        _records = prepared.EvidenceRecords.Select(row => new ImportRecordDisplay(row, _texts)).ToArray();
        _evidence = evidence;
        _references = refs;
        Rows = [];
        SelectedAsset = null;
        Corrections = new[] { new ImportOption<Guid?>(null, _texts["ImportNoCorrection"]) }
            .Concat(batches.Reverse().Select(batch => new ImportOption<Guid?>(batch.Id,
                $"{batch.CommittedAt.ToString("g", _texts.Culture)} · {batch.Id:D} · {string.Join(", ", batch.Assets.Select(a => a.Symbol))}")))
            .ToArray();
        Correction = Corrections.FirstOrDefault(option => option.Value == Correction?.Value) ?? Corrections[0];
        OnPropertyChanged(nameof(EvidenceRecords));
        await RebuildAsync(token);
        Step = ImportStep.Review;
    });

    public bool CanApply => IsConfirm && !IsBusy && !Committed && Confirmed && (!HasRemovals || RemovalsConfirmed);

    [RelayCommand]
    private Task UpdatePreviewAsync() => RunAsync(token => IsReview ? RebuildAsync(token) : Task.CompletedTask);

    [RelayCommand]
    private Task ContinueAsync() => RunAsync(async token =>
    {
        if (!IsReview)
            return;
        await RebuildAsync(token);
        if (SelectedChanges.Count == 0 || SelectedChanges.Any(item => item.Plan.Action == ImportAction.Preserve))
        {
            Notice = _texts["ImportChooseEligible"];
            return;
        }
        Confirmed = RemovalsConfirmed = false;
        Step = ImportStep.Confirm;
    });

    [RelayCommand(CanExecute = nameof(CanApply))]
    private Task ApplyAsync() => RunAsync(async token =>
    {
        if (!IsConfirm || Committed || Plan is not { } plan || _evidence is not { } evidence)
            return;
        if (!Confirmed || HasRemovals && !RemovalsConfirmed)
        {
            Notice = _texts["ImportExplicitConsent"];
            return;
        }
        var consent = new ImportConfirmation(plan.Id, true, RemovalsConfirmed ? RemovalIds.ToImmutableArray() : []);
        var result = await Task.Run(() =>
        {
            var approved = _service.Confirm(plan, consent, evidence, _references, token);
            return approved.Approval is { } approval ? _apply(approval, evidence, _references, token)
                : new ImportCommitResult(ImportCommitStatus.Rejected, Rejection: approved.Status);
        }, token);
        CommitResult = result;
        ReloadedSnapshot = result.Portfolio;
        OnPropertyChanged(nameof(BackupPath));
        OnPropertyChanged(nameof(BatchId));
        Notice = result.Rejection is { } rejection ? _texts[$"ImportApproval{rejection}"] : _texts[$"ImportResult{result.Status}"];
        Step = ImportStep.Result;
    });

    [RelayCommand]
    private Task RetryReloadAsync() => RunAsync(async token =>
    {
        if (!Committed || ReloadedSnapshot is not null)
            return;
        ReloadedSnapshot = await Task.Run(_reload, token);
        Notice = _texts["ImportReloaded"];
    });

    [RelayCommand]
    private void Back()
    {
        if (!CanBack)
            return;
        Confirmed = RemovalsConfirmed = false;
        Notice = null;
        Step = Step == ImportStep.Review ? ImportStep.Source : ImportStep.Review;
    }

    [RelayCommand]
    public void Cancel() => _operation?.Cancel();

    private async Task RebuildAsync(CancellationToken token)
    {
        var choices = Rows.ToDictionary(row => row.Plan.Asset, row => row.ReadChoice(), StringComparer.Ordinal);
        var selected = SelectedAsset?.Plan.Asset;
        var correction = Correction?.Value;
        var plan = await Task.Run(() => _service.Preview(_prepared!, choices, token, correction), token);
        Plan = plan;
        Rows = plan.Assets.Select(item => new ImportReviewRow(item, _texts, choices.GetValueOrDefault(item.Asset))).ToArray();
        SelectedAsset = Rows.FirstOrDefault(row => row.Plan.Asset == selected) ?? Rows.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedChanges));
        OnPropertyChanged(nameof(HasRemovals));
        OnPropertyChanged(nameof(RemovalText));
        OnPropertyChanged(nameof(Diagnostics));
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (IsBusy)
            return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime, _foreground?.Invoke() ?? default);
        _operation = cancellation;
        IsBusy = true;
        Notice = null;
        try
        {
            cancellation.Token.ThrowIfCancellationRequested();
            await action(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { Notice = _texts["ImportResultCancelled"]; }
        catch (Exception error) { ShowError(error); }
        finally
        {
            _operation = null;
            IsBusy = false;
        }
    }

    private void ShowError(Exception error) => Notice = error is FormatException
        ? _texts["ImportInvalidData"] : _texts.Describe(OperationFailure.FromException(error).Kind);

    private static DateTimeOffset ParseDate(string value, TimeZoneInfo zone)
    {
        if (!DateTime.TryParseExact(value.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || zone.IsAmbiguousTime(date) || zone.IsInvalidTime(date))
            throw new FormatException();
        return new DateTimeOffset(date, zone.GetUtcOffset(date));
    }

    partial void OnStepChanged(ImportStep value)
    {
        foreach (var property in new[] { nameof(IsSource), nameof(IsReview), nameof(IsConfirm), nameof(IsResult),
            nameof(StageTitle), nameof(CanBack), nameof(CanRetryReload) })
            OnPropertyChanged(property);
        UpdateApply();
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanBack));
        OnPropertyChanged(nameof(CanRetryReload));
        OnPropertyChanged(nameof(IsIdle));
        UpdateApply();
    }

    partial void OnConfirmedChanged(bool value) => UpdateApply();
    partial void OnRemovalsConfirmedChanged(bool value) => UpdateApply();

    private void UpdateApply()
    {
        OnPropertyChanged(nameof(CanApply));
        ApplyCommand.NotifyCanExecuteChanged();
    }
}
