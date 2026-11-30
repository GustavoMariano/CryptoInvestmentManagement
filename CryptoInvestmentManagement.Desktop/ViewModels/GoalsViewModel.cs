using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Desktop.Converters;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Services.Goals;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public enum GoalFilter { All, Portfolio, Asset, Position }

public sealed record GoalRow(GoalEvaluation Evaluation, string? PositionName, LocalizationSource Texts)
{
    public FinancialGoal Goal => Evaluation.Goal;
    public string Title => Goal.Definition.Name ?? Type;
    public string Type => Texts["GoalType" + Goal.Definition.Type];
    public string Scope => Texts["GoalScope" + Goal.Definition.Scope];
    public string Association => Goal.Definition.Scope switch
    {
        GoalScope.Asset => Goal.Definition.AssetSymbol ?? "",
        GoalScope.Position => PositionName ?? string.Format(Texts.Culture, Texts["GoalPositionMissing"], Goal.Definition.PositionId),
        _ => ""
    };
    public bool HasProgress => Evaluation.RawProgressPercentage.HasValue && Evaluation.VisualProgressPercentage.HasValue;
    public double Progress => (double)Evaluation.VisualProgressPercentage.GetValueOrDefault();
    public string ProgressText => Format(Evaluation.RawProgressPercentage, PortfolioNumberKind.Percent);
    public string ProgressLabel => string.Format(Texts.Culture, Texts["GoalProgress"], ProgressText);
    public string Current => Format(Evaluation.Current, AmountKind(Goal.Definition.Type));
    public string Desired => Format(Evaluation.Desired, AmountKind(Goal.Definition.Type));
    public string DistanceLabel => Texts[Evaluation is { State: GoalState.Achieved, Distance: < 0m } ? "GoalSurplus" : "GoalDistance"];
    public string Distance => Format(Evaluation.State == GoalState.Achieved ? Evaluation.AbsoluteDistance : Evaluation.Distance,
        AmountKind(Goal.Definition.Type));
    public string State => Texts["GoalState" + Evaluation.State];
    public string Quality => Texts["GoalQuality" + Evaluation.Quality];
    public bool IsAchieved => Evaluation.State == GoalState.Achieved;
    public string Direction => Texts[Goal.Definition.Type == GoalType.AssetAveragePrice ? "GoalDecrease" : "GoalIncrease"];
    public string Source => Goal.IsLegacy ? Texts["GoalLegacy"] : "";

    internal static PortfolioNumberKind AmountKind(GoalType type) => type switch
    {
        GoalType.PortfolioReturn or GoalType.PositionReturn => PortfolioNumberKind.Percent,
        GoalType.AssetQuantity => PortfolioNumberKind.Quantity,
        GoalType.AssetAveragePrice or GoalType.AssetQuote => PortfolioNumberKind.UnitUsd,
        _ => PortfolioNumberKind.Usd
    };

    private string Format(decimal? value, PortfolioNumberKind kind) => PortfolioNumberConverter.Format(value, kind, Texts.Culture);
}

public sealed partial class GoalEditor : ObservableObject
{
    private readonly LocalizationSource _texts;
    private readonly IReadOnlyList<PositionChoice> _positions;
    private readonly FinancialGoal? _existing;
    private System.Globalization.CultureInfo _culture;
    private bool _requiresCorrection;
    [ObservableProperty] private GoalType _type;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _desired = "";
    [ObservableProperty] private string _asset = "";
    [ObservableProperty] private int? _positionId;
    [ObservableProperty] private string? _error;

    partial void OnDesiredChanged(string value) => _requiresCorrection = false;

    public GoalEditor(LocalizationSource texts, IReadOnlyList<PositionChoice> positions, FinancialGoal? existing)
    {
        _texts = texts;
        _culture = texts.Culture;
        _positions = positions;
        _existing = existing;
        _type = existing?.Definition.Type ?? GoalType.PortfolioValue;
        if (existing is { Definition: var definition })
        {
            _name = definition.Name ?? "";
            _desired = DecimalInput.Format(definition.Desired, _culture);
            _asset = definition.AssetSymbol ?? "";
            _positionId = definition.PositionId;
        }
    }

    public Guid? Id => _existing?.Id;
    public bool IsLegacy => _existing?.IsLegacy == true;
    public string Heading => _texts[Id.HasValue ? "GoalEdit" : "GoalAdd"];
    public IReadOnlyList<PageChoice<GoalType>> Types => Enum.GetValues<GoalType>()
        .Select(type => new PageChoice<GoalType>(type, "GoalType" + type, _texts)).ToArray();
    public GoalScope Scope => new GoalDraft(Type, 1m).Scope;
    public bool NeedsAsset => Scope == GoalScope.Asset;
    public bool NeedsPosition => Scope == GoalScope.Position;
    public string LimitLabel => _texts[GoalRow.AmountKind(Type) switch
    {
        PortfolioNumberKind.Percent => "GoalDesiredPercent",
        PortfolioNumberKind.Quantity => "GoalDesiredQuantity",
        _ => "GoalDesiredUsd"
    }];

    public IReadOnlyList<PositionChoice> Positions => PositionId is int id && _positions.All(item => item.Id != id) &&
        _existing?.Definition.PositionId == id
        ? [.._positions, new PositionChoice(id, _texts["HistoryDeletedPosition"])]
        : _positions;

    partial void OnTypeChanged(GoalType value)
    {
        OnPropertyChanged(nameof(NeedsAsset));
        OnPropertyChanged(nameof(NeedsPosition));
        OnPropertyChanged(nameof(LimitLabel));
        Error = null;
    }

    public GoalDraft? ReadDraft()
    {
        Error = null;
        if (_requiresCorrection || !DecimalInput.TryParse(Desired, _culture, out var amount))
        {
            Error = _texts["GoalInvalidAmount"];
            return null;
        }
        if (NeedsAsset && MarketPrice.NormalizeSymbol(Asset) is null)
        {
            Error = _texts["GoalInvalidAsset"];
            return null;
        }
        if (NeedsPosition && (PositionId is null || Positions.All(position => position.Id != PositionId)))
        {
            Error = _texts["GoalInvalidPosition"];
            return null;
        }

        try { return new GoalDraft(Type, amount, NeedsAsset ? Asset : null, NeedsPosition ? PositionId : null, Name).Validate(); }
        catch (ArgumentException)
        {
            Error = _texts["GoalInvalidAmount"];
            return null;
        }
    }

    public void Relocalize()
    {
        if (!_requiresCorrection && !string.IsNullOrWhiteSpace(Desired))
        {
            if (DecimalInput.TryParse(Desired, _culture, out var amount))
                Desired = DecimalInput.Format(amount, _texts.Culture);
            else
                _requiresCorrection = true;
        }
        _culture = _texts.Culture;
        OnPropertyChanged(nameof(Types));
        OnPropertyChanged(nameof(Type));
        OnPropertyChanged(nameof(Positions));
        OnPropertyChanged(nameof(PositionId));
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(LimitLabel));
        Error = null;
    }
}

public sealed partial class GoalsViewModel(LocalizationSource texts, DesktopServices services, PortfolioViewModel portfolio,
    IManagementDialogs dialogs) : FeaturePage(texts, services)
{
    private IReadOnlyList<FinancialGoal> _goals = [];
    private GoalFilter _filter;
    private PortfolioSnapshot? _snapshot;

    [ObservableProperty] private GoalEditor? _editor;
    [ObservableProperty] private GoalRow? _selectedGoal;

    partial void OnSelectedGoalChanged(GoalRow? value)
    {
        EditCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    public IReadOnlyList<PageChoice<GoalFilter>> Filters => Enum.GetValues<GoalFilter>()
        .Select(filter => new PageChoice<GoalFilter>(filter, "GoalScope" + filter, Texts)).ToArray();

    public GoalFilter Filter
    {
        get => _filter;
        set { if (SetProperty(ref _filter, value)) Evaluate(); }
    }

    public IReadOnlyList<GoalRow> Rows { get; private set; } = [];
    public bool IsEmpty => Rows.Count == 0;
    public bool IsEditing => Editor is not null;
    partial void OnEditorChanged(GoalEditor? value) => OnPropertyChanged(nameof(IsEditing));

    public void UseSnapshot(PortfolioSnapshot? snapshot)
    {
        _snapshot = snapshot;
        Evaluate();
    }

    public void Relocalize()
    {
        OnPropertyChanged(nameof(Filters));
        OnPropertyChanged(nameof(Filter));
        Editor?.Relocalize();
        Evaluate();
        RelocalizeMessage();
    }

    public void ResetEditor() => Editor = null;

    [RelayCommand]
    private Task ReloadAsync() => RunAsync(DiagnosticEvent.WalletRead, LoadAsync);

    [RelayCommand]
    private void Add() => Editor = new GoalEditor(Texts, Choices(), null);

    private bool CanManageSelection() => SelectedGoal is not null;

    [RelayCommand(CanExecute = nameof(CanManageSelection))]
    private void Edit()
    {
        if (SelectedGoal is { Goal: var goal })
            Editor = new GoalEditor(Texts, Choices(), goal);
    }

    [RelayCommand]
    private void CancelEdit() => Editor = null;

    [RelayCommand]
    private Task SaveAsync() => RunAsync(DiagnosticEvent.PositionWrite, async token =>
    {
        if (Editor is not { } editor || editor.ReadDraft() is not { } draft)
            return;

        FinancialGoal? saved = null;
        await portfolio.RunWalletOperationAsync(() =>
        {
            saved = editor.Id is Guid id ? Services.Goals.Update(id, draft) : Services.Goals.Create(draft);
        }, reload: editor.IsLegacy, invalidateRefresh: editor.IsLegacy);
        if (token.IsCancellationRequested)
            return;
        if (saved is not null)
            Editor = null;
        await LoadAsync(token);
        ShowPageMessage(saved is null ? "ErrorMissing" : "GoalSaved");
    });

    [RelayCommand(CanExecute = nameof(CanManageSelection))]
    private Task DeleteAsync() => RunAsync(DiagnosticEvent.PositionWrite, async token =>
    {
        if (SelectedGoal is not { } row || !dialogs.Confirm("GoalDelete", row.Title, "GoalDeleteNotice", "GoalDeleteAction", "GoalDeleteDialog"))
            return;
        var deleted = false;
        await portfolio.RunWalletOperationAsync(() => deleted = Services.Goals.Delete(row.Goal.Id),
            reload: row.Goal.IsLegacy, invalidateRefresh: true);
        if (token.IsCancellationRequested)
            return;
        if (Editor?.Id == row.Goal.Id)
            Editor = null;
        await LoadAsync(token);
        ShowPageMessage(deleted ? "GoalDeleted" : "ErrorMissing");
    });

    private async Task LoadAsync(CancellationToken token)
    {
        var goals = await Task.Run(Services.Goals.GetAll, token);
        if (token.IsCancellationRequested)
            return;
        _goals = goals;
        Evaluate();
    }

    private PositionChoice[] Choices() => _snapshot?.Summary.Positions.Select(row => new PositionChoice(row.Id, row.Symbol)).ToArray() ?? [];

    private void Evaluate()
    {
        var selected = SelectedGoal?.Goal.Id;
        var goals = Filter == GoalFilter.All ? _goals : _goals.Where(goal => (int)goal.Definition.Scope + 1 == (int)Filter);
        var results = _snapshot is { } snapshot ? FinancialGoalService.Evaluate(goals, snapshot) :
            goals.Select(goal => new GoalEvaluation(goal, null, null, null, null, null, GoalState.InsufficientData, GoalDataQuality.Unavailable)).ToArray();
        var choices = Choices().ToDictionary(row => row.Id);
        Rows = results.Select(result => new GoalRow(result,
            result.Goal.Definition.PositionId is int id && choices.TryGetValue(id, out var choice) ? choice.Label : null, Texts)).ToArray();
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(IsEmpty));
        SelectedGoal = Rows.FirstOrDefault(row => row.Goal.Id == selected);
    }
}
