using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Simulations;
using CryptoInvestmentManagement.Services.Portfolio;
using CryptoInvestmentManagement.Services.Presentation;
using SimulationAmounts = CryptoInvestmentManagement.Domain.Simulations.PositionAmounts;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal enum SimulatorTool { Contribution, TargetAverage, FutureValue, ProfitTarget, PartialSale, Projection, BreakEven }
internal enum SimulationAlternative { Usd, Percent, Quantity, General, PerAsset }

internal sealed record SimulationField(string Key, string Label, string? Asset = null, int? PositionId = null)
{
    public string Input { get; set; } = "";
    public bool RequiresCorrection { get; set; }
}

internal sealed record SimulationValue(string Key, decimal? Value, FinancialNumberKind Kind);

internal sealed class SimulatorForm(SimulatorTool tool, CultureInfo culture, Func<string, string> text,
    Func<PortfolioSnapshot?> snapshot)
{
    private static readonly string[] Holdings = ["SimQuantity", "SimInvested"];
    private readonly Func<PortfolioSnapshot?> _snapshot = snapshot;
    private readonly Func<string, string> _text = text;
    private CultureInfo _culture = culture;
    public SimulatorTool Tool { get; } = tool;
    public SimulationAlternative Alternative { get; private set; } = AlternativeChoices(tool).FirstOrDefault();
    public IReadOnlyList<SimulationField> Fields { get; private set; } = [];
    public IReadOnlyList<PortfolioSimulationPosition> Positions => _snapshot()?.GetSimulationPositions() ?? [];
    public object? Outcome { get; private set; }
    public SimulationStatus? Status { get; private set; }
    public string? Error { get; private set; }

    public void ClearResult()
    {
        Outcome = null;
        Status = null;
        Error = null;
    }

    public bool RefreshFields(CultureInfo culture, SimulationAlternative alternative, bool reset = false)
    {
        Alternative = alternative;
        var next = BuildFields();
        if (!reset && culture.Equals(_culture) &&
            next.Select(field => (field.Key, field.Label)).SequenceEqual(Fields.Select(field => (field.Key, field.Label))))
            return false;

        var old = reset ? new Dictionary<string, SimulationField>() : Fields.ToDictionary(field => field.Key);
        foreach (var field in next)
        {
            if (old.TryGetValue(field.Key, out var previous))
            {
                field.Input = previous.Input;
                field.RequiresCorrection = previous.RequiresCorrection;
                if (!culture.Equals(_culture) && !field.RequiresCorrection && field.Input.Trim().Length > 0)
                {
                    if (DecimalInput.TryParse(field.Input, _culture, out var number))
                        field.Input = DecimalInput.Format(number, culture);
                    else
                        field.RequiresCorrection = true;
                }
            }
            else if (Tool == SimulatorTool.Contribution && Holdings.Contains(field.Key))
                field.Input = "0";
        }
        _culture = culture;
        Fields = next;
        return true;
    }

    public void UsePosition(PortfolioSimulationPosition row)
    {
        Set("SimQuantity", row.Amounts.Quantity);
        Set("SimInvested", row.Amounts.InvestedUsd);
    }

    public void UseQuote(decimal quote)
    {
        Set(Tool switch
        {
            SimulatorTool.FutureValue or SimulatorTool.BreakEven => "SimReference",
            SimulatorTool.PartialSale => "SimSalePrice",
            _ => "SimPurchasePrice"
        }, quote);
        ClearResult();
    }

    private void Set(string key, decimal value)
    {
        if (Fields.FirstOrDefault(field => field.Key == key) is not { } field)
            return;
        field.Input = DecimalInput.Format(value, _culture);
        field.RequiresCorrection = false;
    }

    public void Calculate()
    {
        ClearResult();
        try
        {
            if (Tool == SimulatorTool.Projection)
                CalculateProjection();
            else
            {
                var amounts = new SimulationAmounts(Required("SimQuantity"), Required("SimInvested"));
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
            Error = string.Format(_culture, _text("SimInvalidField"), error.Label);
        }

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
            else if (field.PositionId is int id)
                unresolved.Add(Enumerable.Range(0, rows.Count).First(index => rows[index].Id == id), price);
        }
        SetResult(PortfolioSimulator.WithAssetPrices(rows, assets, unresolved));
    }

    private void SetResult<T>(SimulationResult<T> result) where T : class
    {
        Status = result.Status;
        Outcome = result.Value;
        Error = result.Status switch
        {
            SimulationStatus.InvalidInput => string.Format(_culture, _text("SimInvalidField"), _text(result.Parameter switch
            {
                "Quantity" => "SimQuantity", "InvestedUsd" => "SimInvested", "purchasePriceUsd" => "SimPurchasePrice",
                "contributionUsd" => "SimContribution", "targetAverageUsd" => "SimDesiredAverage",
                "futurePriceUsd" => "SimFuturePrice", "referencePriceUsd" => "SimReference", "salePriceUsd" => "SimSalePrice",
                "soldQuantity" => "SimSoldQuantity", "soldPercentage" => "SimSoldPercent",
                "desiredProfitUsd" => "SimDesiredProfit", "desiredReturnPercentage" => "SimDesiredReturn",
                "changePercentage" => "SimChange", _ => "SimInputs"
            })),
            SimulationStatus.Impossible => _text("SimImpossible"),
            SimulationStatus.PrecisionLimit => _text("SimPrecision"),
            _ => null
        };
    }


    public IReadOnlyList<SimulationValue> ResultValues()
    {
        const FinancialNumberKind usd = FinancialNumberKind.Usd;
        const FinancialNumberKind unit = FinancialNumberKind.UnitUsd;
        const FinancialNumberKind qty = FinancialNumberKind.Quantity;
        const FinancialNumberKind pct = FinancialNumberKind.Percent;
        static SimulationValue R(string key, decimal? value, FinancialNumberKind kind = usd) => new(key, value, kind);
        return Outcome switch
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
    }

    public string? Summary() => Outcome switch
    {
        BreakEvenOutcome { ReferenceRelation: { } relation } => _text("SimRelation" + relation),
        PortfolioProjectionOutcome projection => string.Format(_culture, _text("SimCoverage"),
            _text("FinanceCoverage" + projection.Reference.Coverage),
            _text("FinanceCoverage" + projection.Projected.Coverage)) +
            (projection.ComparisonPrecisionLimited || projection.Reference.HasPrecisionLimit || projection.Projected.HasPrecisionLimit
                ? " · " + _text("SimPrecision") : ""),
        _ => null
    };

    private decimal Required(string key) => Read(key).GetValueOrDefault();

    private decimal? Read(string key, bool optional = false)
    {
        var field = Fields.Single(item => item.Key == key);
        if (optional && string.IsNullOrWhiteSpace(field.Input))
            return null;
        if (field.RequiresCorrection || !DecimalInput.TryParse(field.Input, _culture, out var parsed))
            throw new InvalidInput(field.Label);
        return parsed;
    }

    public static SimulationAlternative[] AlternativeChoices(SimulatorTool tool) => tool switch
    {
        SimulatorTool.ProfitTarget => [SimulationAlternative.Usd, SimulationAlternative.Percent],
        SimulatorTool.PartialSale => [SimulationAlternative.Quantity, SimulationAlternative.Percent],
        SimulatorTool.Projection => [SimulationAlternative.General, SimulationAlternative.PerAsset],
        _ => []
    };

    private SimulationField[] BuildFields()
    {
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
        return Tool == SimulatorTool.Projection && Alternative == SimulationAlternative.PerAsset
            ? BuildProjectionFields() : keys.Select(key => new SimulationField(key, _text(key))).ToArray();
    }

    private SimulationField[] BuildProjectionFields()
    {
        var fields = new List<SimulationField>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in Positions)
        {
            if (row.ResolvedAsset is { } asset && known.Add(asset))
                fields.Add(new SimulationField("asset:" + asset, $"{row.Symbol} · {asset}", asset));
            else if (row.ResolvedAsset is null)
                fields.Add(new SimulationField("position:" + row.Id, $"{row.Symbol} · #{row.Id}", PositionId: row.Id));
        }
        return fields.ToArray();
    }

    private sealed class InvalidInput(string label) : Exception
    {
        public string Label { get; } = label;
    }
}
