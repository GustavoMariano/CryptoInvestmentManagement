using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Desktop.Converters;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Simulations;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public enum SimulatorTool { Contribution, TargetAverage, FutureValue, ProfitTarget, PartialSale, Projection, BreakEven }
public enum SimulationAlternative { Usd, Percent, Quantity, General, PerAsset }

public sealed partial class SimulationField(string key, string label, string? asset = null, int? index = null) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public string? Asset { get; } = asset;
    public int? Index { get; } = index;
    [ObservableProperty] private string _input = "";
    internal bool RequiresCorrection { get; set; }
    partial void OnInputChanged(string value) => RequiresCorrection = false;
}

public sealed record ProjectionRow(ProjectedPosition Position, LocalizationSource Texts)
{
    public string Asset => new PositionChoice(Position.Position.Id, Position.Position.Symbol).Label;
    public string Reference => PortfolioNumberConverter.Format(Position.ReferenceValueUsd, PortfolioNumberKind.Usd, Texts.Culture);
    public string FuturePrice => PortfolioNumberConverter.Format(Position.ProjectedPriceUsd, PortfolioNumberKind.UnitUsd, Texts.Culture);
    public string Value => PortfolioNumberConverter.Format(Position.ProjectedValueUsd, PortfolioNumberKind.Usd, Texts.Culture);
    public string Profit => PortfolioNumberConverter.Format(Position.ProjectedProfitUsd, PortfolioNumberKind.Usd, Texts.Culture);
    public string Return => PortfolioNumberConverter.Format(Position.ProjectedReturnPercentage, PortfolioNumberKind.Percent, Texts.Culture);
    public string Weight => PortfolioNumberConverter.Format(Position.ProjectedAssetWeightPercentage, PortfolioNumberKind.Percent, Texts.Culture);
    public string Precision => Position.ProjectionPrecisionLimited || Position.ReferencePrecisionLimited ? Texts["SimPrecision"] : "";
}

public sealed partial class SimulatorsViewModel : ObservableObject
{
    private static readonly string[] Holdings = ["SimQuantity", "SimInvested"];
    private readonly LocalizationSource _texts;
    private readonly Func<PortfolioSnapshot?> _snapshot;
    private CultureInfo _inputCulture;
    private SimulatorTool _tool;
    private SimulationAlternative _alternative;
    private PositionChoice? _position;
    private string? _status;
    private object? _outcome;

    public SimulatorsViewModel(LocalizationSource texts, Func<PortfolioSnapshot?> snapshot)
    {
        _texts = texts;
        _snapshot = snapshot;
        _inputCulture = texts.Culture;
        ResetFields();
    }

    public IReadOnlyList<PageChoice<SimulatorTool>> Tools => Enum.GetValues<SimulatorTool>()
        .Select(value => new PageChoice<SimulatorTool>(value, "Tool" + value, _texts)).ToArray();

    public IReadOnlyList<PageChoice<SimulationAlternative>> Alternatives => AlternativeChoices(Tool)
        .Select(value => new PageChoice<SimulationAlternative>(value, "SimMode" + value, _texts)).ToArray();

    public SimulatorTool Tool
    {
        get => _tool;
        set
        {
            if (!SetProperty(ref _tool, value))
                return;
            _alternative = AlternativeChoices(value).FirstOrDefault();
            Position = null;
            OnPropertyChanged(nameof(Alternative));
            OnPropertyChanged(nameof(Alternatives));
            OnPropertyChanged(nameof(HasAlternatives));
            OnPropertyChanged(nameof(UsesPosition));
            ResetFields();
        }
    }

    public SimulationAlternative Alternative
    {
        get => _alternative;
        set
        {
            if (!AlternativeChoices(Tool).Contains(value) || !SetProperty(ref _alternative, value))
                return;
            ResetFields(keepValues: true);
        }
    }

    public PositionChoice? Position
    {
        get => _position;
        set
        {
            if (!SetProperty(ref _position, value))
                return;
            if (FindPosition() is { } selected)
            {
                SetField("SimQuantity", selected.Amounts.Quantity);
                SetField("SimInvested", selected.Amounts.InvestedUsd);
            }
            OnPropertyChanged(nameof(ReferenceQuote));
            OnPropertyChanged(nameof(HasReferenceQuote));
        }
    }

    public IReadOnlyList<PositionChoice> Positions { get; private set; } = [];
    public IReadOnlyList<SimulationField> Fields { get; private set; } = [];
    public IReadOnlyList<ResultValue> Results { get; private set; } = [];
    public IReadOnlyList<ProjectionRow> Projection { get; private set; } = [];
    public bool HasProjection => Projection.Count > 0;
    public bool HasAlternatives => Alternatives.Count > 0;
    public bool UsesPosition => Tool != SimulatorTool.Projection;
    public bool HasReferenceQuote => Tool is not SimulatorTool.ProfitTarget && FindPosition()?.ReferencePriceUsd is not null;
    public string ReferenceQuote => Format(FindPosition()?.ReferencePriceUsd, PortfolioNumberKind.UnitUsd);
    public object? Outcome => _outcome;
    public SimulationStatus? Status { get; private set; }
    public string? StatusText => _status;

    public void RefreshPositions()
    {
        var next = _snapshot()?.GetSimulationPositions().Select(row => new PositionChoice(row.Id, row.Symbol)).ToArray() ?? [];
        if (!Positions.SequenceEqual(next))
        {
            var selected = Position?.Id;
            Positions = next;
            _position = selected is int id ? Positions.FirstOrDefault(row => row.Id == id) : null;
            OnPropertyChanged(nameof(Positions));
            OnPropertyChanged(nameof(Position));
        }
        if (Tool == SimulatorTool.Projection && Alternative == SimulationAlternative.PerAsset &&
            !Fields.Select(field => (field.Key, field.Index))
                .SequenceEqual(BuildProjectionFields().Select(field => (field.Key, field.Index))))
            ResetFields(keepValues: true);
        OnPropertyChanged(nameof(ReferenceQuote));
        OnPropertyChanged(nameof(HasReferenceQuote));
    }

    public void Relocalize()
    {
        var previous = Outcome;
        var previousStatus = Status;
        foreach (var field in Fields)
        {
            if (field.RequiresCorrection || string.IsNullOrWhiteSpace(field.Input))
                continue;
            if (DecimalInput.TryParse(field.Input, _inputCulture, out var value))
                field.Input = DecimalInput.Format(value, _texts.Culture);
            else
                field.RequiresCorrection = true;
        }
        _inputCulture = _texts.Culture;
        ResetFields(keepValues: true);
        if (previous is not null)
        {
            _outcome = previous;
            Status = previousStatus;
            PresentOutcome();
        }
        else if (previousStatus.HasValue)
            Calculate();
        OnPropertyChanged(nameof(Tools));
        OnPropertyChanged(nameof(Alternatives));
        OnPropertyChanged(nameof(Alternative));
        OnPropertyChanged(nameof(Tool));
        OnPropertyChanged(nameof(ReferenceQuote));
    }

    [RelayCommand]
    private void UseQuote()
    {
        if (FindPosition()?.ReferencePriceUsd is not decimal quote)
            return;
        var field = Tool switch
        {
            SimulatorTool.FutureValue or SimulatorTool.BreakEven => "SimReference",
            SimulatorTool.PartialSale => "SimSalePrice",
            SimulatorTool.ProfitTarget => "",
            _ => "SimPurchasePrice"
        };
        if (field.Length > 0)
            SetField(field, quote);
    }

    [RelayCommand]
    private void Reset()
    {
        Position = null;
        ResetFields();
    }

    [RelayCommand]
    private void Calculate()
    {
        _outcome = null;
        Results = [];
        Projection = [];
        Status = null;
        _status = null;
        try
        {
            if (Tool == SimulatorTool.Projection)
                CalculateProjection();
            else
            {
                var amounts = new PositionAmounts(Read("SimQuantity").GetValueOrDefault(), Read("SimInvested").GetValueOrDefault());
                switch (Tool)
                {
                    case SimulatorTool.Contribution:
                        SetResult(ContributionSimulator.AfterPurchase(amounts, Required("SimPurchasePrice"), Required("SimContribution")));
                        break;
                    case SimulatorTool.TargetAverage:
                        SetResult(ContributionSimulator.ForTargetAverage(amounts, Required("SimPurchasePrice"), Required("SimDesiredAverage")));
                        break;
                    case SimulatorTool.FutureValue:
                        SetResult(PositionSimulator.FutureValue(amounts, Required("SimFuturePrice"), Read("SimReference", optional: true)));
                        break;
                    case SimulatorTool.ProfitTarget:
                        SetResult(Alternative == SimulationAlternative.Percent
                            ? PositionSimulator.QuoteForReturn(amounts, Required("SimDesiredReturn"))
                            : PositionSimulator.QuoteForProfit(amounts, Required("SimDesiredProfit")));
                        break;
                    case SimulatorTool.PartialSale:
                        SetResult(Alternative == SimulationAlternative.Percent
                            ? SaleSimulator.ByPercentage(amounts, Required("SimSalePrice"), Required("SimSoldPercent"))
                            : SaleSimulator.ByQuantity(amounts, Required("SimSalePrice"), Required("SimSoldQuantity")));
                        break;
                    case SimulatorTool.BreakEven:
                        SetResult(PositionSimulator.BreakEven(amounts, Read("SimReference", optional: true)));
                        break;
                }
            }
        }
        catch (InvalidInput error)
        {
            Status = SimulationStatus.InvalidInput;
            _status = string.Format(_texts.Culture, _texts["SimInvalidField"], error.Label);
        }
        PresentOutcome();
    }

    private void CalculateProjection()
    {
        var rows = _snapshot()?.GetSimulationPositions() ?? [];
        if (Alternative == SimulationAlternative.General)
        {
            SetResult(PortfolioSimulator.WithGeneralChange(rows, Required("SimChange")));
            return;
        }

        var assets = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var unresolved = new Dictionary<int, decimal>();
        foreach (var field in Fields)
        {
            if (Read(field.Key, optional: true) is not decimal price)
                continue;
            if (price < 0)
                throw new InvalidInput(field.Label);
            if (field.Asset is { } asset)
                assets.Add(asset, price);
            else if (field.Index is int index)
                unresolved.Add(index, price);
        }
        SetResult(PortfolioSimulator.WithAssetPrices(rows, assets, unresolved));
    }

    private void SetResult<T>(SimulationResult<T> result) where T : class
    {
        Status = result.Status;
        _outcome = result.Value;
        _status = result.Status switch
        {
            SimulationStatus.InvalidInput => string.Format(_texts.Culture, _texts["SimInvalidField"], _texts[result.Parameter switch
            {
                "Quantity" => "SimQuantity", "InvestedUsd" => "SimInvested", "purchasePriceUsd" => "SimPurchasePrice",
                "contributionUsd" => "SimContribution", "targetAverageUsd" => "SimDesiredAverage",
                "futurePriceUsd" => "SimFuturePrice", "referencePriceUsd" => "SimReference", "salePriceUsd" => "SimSalePrice",
                "soldQuantity" => "SimSoldQuantity", "soldPercentage" => "SimSoldPercent",
                "desiredProfitUsd" => "SimDesiredProfit", "desiredReturnPercentage" => "SimDesiredReturn",
                "changePercentage" => "SimChange", _ => "SimInputs"
            }]),
            SimulationStatus.Impossible => _texts["SimImpossible"],
            SimulationStatus.PrecisionLimit => _texts["SimPrecision"],
            _ => null
        };
    }

    private void PresentOutcome()
    {
        const PortfolioNumberKind usd = PortfolioNumberKind.Usd;
        const PortfolioNumberKind unit = PortfolioNumberKind.UnitUsd;
        const PortfolioNumberKind qty = PortfolioNumberKind.Quantity;
        const PortfolioNumberKind pct = PortfolioNumberKind.Percent;
        ResultValue R(string key, decimal? value, PortfolioNumberKind kind = usd) =>
            new(_texts[key], value, kind, _texts)
            {
                IsPrimary = key switch
                {
                    "SimNewAverage" or "SimContributionRequired" or "SimRequiredQuote" or "SimProceeds" or "SimRealizedProfit" => true,
                    "SimBreakEvenPrice" => Tool == SimulatorTool.BreakEven,
                    "SimProjectedValue" => Outcome is not PortfolioProjectionOutcome { Projected.ValueUsd: null },
                    "SimProjectedSubtotal" => Outcome is PortfolioProjectionOutcome { Projected.ValueUsd: null },
                    _ => false
                }
            };
        Results = Outcome switch
        {
            ContributionOutcome c => [R("SimPreviousAverage", c.PreviousAverageUsd, unit), R("SimNewAverage", c.NewAverageUsd, unit),
                R("SimAverageChange", c.AverageChangeUsd, unit), R("SimAverageChangePct", c.AverageChangePercentage, pct),
                R("SimAcquired", c.AcquiredQuantity, qty), R("SimFinalQuantity", c.FinalQuantity, qty), R("SimFinalCapital", c.FinalInvestedUsd)],
            TargetAverageOutcome t => [R("SimPreviousAverage", t.Purchase.PreviousAverageUsd, unit), R("SimDesiredAverage", t.TargetAverageUsd, unit),
                R("SimContributionRequired", t.RequiredContributionUsd), R("SimAcquired", t.Purchase.AcquiredQuantity, qty),
                R("SimFinalQuantity", t.Purchase.FinalQuantity, qty), R("SimFinalCapital", t.Purchase.FinalInvestedUsd)],
            FutureValueOutcome f => [R("SimProjectedValue", f.FutureValueUsd), R("SimProfit", f.ProjectedProfitUsd),
                R("SimReturn", f.ProjectedReturnPercentage, pct), R("SimAverage", f.AveragePriceUsd, unit),
                R("SimBreakEvenPrice", f.BreakEvenPriceUsd, unit), R("SimReferenceValue", f.ReferenceValueUsd),
                R("SimValueChange", f.ValueChangeUsd), R("SimValueChangePct", f.ValueChangePercentage, pct)],
            ProfitTargetOutcome p => [R("SimRequiredQuote", p.RequiredPriceUsd, unit), R("SimDesiredValue", p.RequiredValueUsd),
                R("SimDesiredProfit", p.DesiredProfitUsd), R("SimDesiredReturn", p.DesiredReturnPercentage, pct), R("SimAverage", p.AveragePriceUsd, unit)],
            SaleOutcome s => [R("SimSoldQuantity", s.SoldQuantity, qty), R("SimSoldPercent", s.SoldPercentage, pct),
                R("SimProceeds", s.ProceedsUsd), R("SimSoldCost", s.SoldCostUsd), R("SimRealizedProfit", s.RealizedProfitUsd),
                R("SimRealizedReturn", s.RealizedReturnPercentage, pct), R("SimRemainingQuantity", s.RemainingQuantity, qty),
                R("SimRemainingCost", s.RemainingCostUsd), R("SimRemainingValue", s.RemainingValueUsd),
                R("SimRemainingProfit", s.RemainingProfitUsd), R("SimRemainingReturn", s.RemainingReturnPercentage, pct),
                R("SimRemainingAverage", s.RemainingAverageUsd, unit)],
            BreakEvenOutcome b => [R("SimBreakEvenPrice", b.BreakEvenPriceUsd, unit), R("SimReference", b.ReferencePriceUsd, unit),
                R("SimRequiredChange", b.RequiredChangeUsd, unit), R("SimRequiredChangePct", b.RequiredChangePercentage, pct)],
            PortfolioProjectionOutcome p => [R("SimInvested", p.InvestedUsd), R("SimReferenceValue", p.Reference.ValueUsd),
                R("SimReferenceSubtotal", p.Reference.ValuedSubtotalUsd), R("SimReferenceProfit", p.Reference.ProfitUsd),
                R("SimReferenceReturn", p.Reference.ReturnPercentage, pct), R("SimProjectedValue", p.Projected.ValueUsd),
                R("SimProjectedSubtotal", p.Projected.ValuedSubtotalUsd), R("SimProfit", p.Projected.ProfitUsd),
                R("SimReturn", p.Projected.ReturnPercentage, pct), R("SimValueChange", p.ValueChangeUsd),
                R("SimValueChangePct", p.ValueChangePercentage, pct)],
            _ => []
        };
        Results = Results.OrderByDescending(result => result.IsPrimary).ToArray();
        Projection = Outcome is PortfolioProjectionOutcome projection
            ? projection.Positions.Select(row => new ProjectionRow(row, _texts)).ToArray() : [];
        if (Outcome is BreakEvenOutcome { ReferenceRelation: { } relation })
            _status = _texts["SimRelation" + relation];
        if (Outcome is PortfolioProjectionOutcome summary)
        {
            _status = string.Format(_texts.Culture, _texts["SimCoverage"],
                _texts["Coverage" + summary.Reference.Coverage], _texts["Coverage" + summary.Projected.Coverage]);
            if (summary.ComparisonPrecisionLimited || summary.Reference.HasPrecisionLimit || summary.Projected.HasPrecisionLimit)
                _status += " · " + _texts["SimPrecision"];
        }
        OnPropertyChanged(nameof(Results));
        OnPropertyChanged(nameof(Projection));
        OnPropertyChanged(nameof(HasProjection));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusText));
    }

    private decimal Required(string key) => Read(key).GetValueOrDefault();

    private decimal? Read(string key, bool optional = false)
    {
        var field = Fields.Single(item => item.Key == key);
        if (optional && string.IsNullOrWhiteSpace(field.Input))
            return null;
        if (field.RequiresCorrection || !DecimalInput.TryParse(field.Input, _inputCulture, out var parsed))
            throw new InvalidInput(field.Label);
        return parsed;
    }

    private string Format(decimal? value, PortfolioNumberKind kind) => PortfolioNumberConverter.Format(value, kind, _texts.Culture);

    private void SetField(string key, decimal value)
    {
        if (Fields.FirstOrDefault(field => field.Key == key) is { } field)
            field.Input = DecimalInput.Format(value, _inputCulture);
    }

    private PortfolioSimulationPosition? FindPosition() => Position is { } selected
        ? _snapshot()?.GetSimulationPositions().FirstOrDefault(row => row.Id == selected.Id) : null;

    private static SimulationAlternative[] AlternativeChoices(SimulatorTool tool) => tool switch
    {
        SimulatorTool.ProfitTarget => [SimulationAlternative.Usd, SimulationAlternative.Percent],
        SimulatorTool.PartialSale => [SimulationAlternative.Quantity, SimulationAlternative.Percent],
        SimulatorTool.Projection => [SimulationAlternative.General, SimulationAlternative.PerAsset],
        _ => []
    };

    private void ResetFields(bool keepValues = false)
    {
        var previous = keepValues ? Fields.ToDictionary(field => field.Key, StringComparer.Ordinal) : [];
        string[] keys = Tool switch
        {
            SimulatorTool.Contribution => [.. Holdings, "SimPurchasePrice", "SimContribution"],
            SimulatorTool.TargetAverage => [.. Holdings, "SimPurchasePrice", "SimDesiredAverage"],
            SimulatorTool.FutureValue => [.. Holdings, "SimFuturePrice", "SimReference"],
            SimulatorTool.ProfitTarget => [.. Holdings, Alternative == SimulationAlternative.Percent ? "SimDesiredReturn" : "SimDesiredProfit"],
            SimulatorTool.PartialSale => [.. Holdings, "SimSalePrice", Alternative == SimulationAlternative.Percent ? "SimSoldPercent" : "SimSoldQuantity"],
            SimulatorTool.BreakEven => [.. Holdings, "SimReference"],
            SimulatorTool.Projection when Alternative == SimulationAlternative.General => ["SimChange"],
            _ => []
        };
        Fields = Tool == SimulatorTool.Projection && Alternative == SimulationAlternative.PerAsset
            ? BuildProjectionFields() : keys.Select(key => new SimulationField(key, _texts[key])).ToArray();
        foreach (var field in Fields)
        {
            if (previous.TryGetValue(field.Key, out var value))
            {
                field.Input = value.Input;
                field.RequiresCorrection = value.RequiresCorrection;
            }
            else if (field.Key is "SimQuantity" or "SimInvested" && Tool == SimulatorTool.Contribution)
                field.Input = "0";
            field.PropertyChanged += (_, _) => ClearOutcome();
        }
        OnPropertyChanged(nameof(Fields));
        ClearOutcome();
    }

    private void ClearOutcome()
    {
        _outcome = null;
        Status = null;
        _status = null;
        PresentOutcome();
    }

    private SimulationField[] BuildProjectionFields()
    {
        var rows = _snapshot()?.GetSimulationPositions() ?? [];
        var fields = new List<SimulationField>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (row.ResolvedAsset is { } asset && known.Add(asset))
                fields.Add(new SimulationField("asset:" + asset, $"{row.Symbol} · {asset}", asset));
            else if (row.ResolvedAsset is null)
                fields.Add(new SimulationField("position:" + row.Id, new PositionChoice(row.Id, row.Symbol).Label, index: index));
        }
        return fields.ToArray();
    }

    private sealed class InvalidInput(string label) : Exception
    {
        public string Label { get; } = label;
    }
}
