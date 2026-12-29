using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;

namespace CryptoInvestmentManagement.Domain.Simulations;

public sealed record PortfolioSimulationPosition(int Id, string? Symbol, PositionAmounts Amounts,
    decimal? ReferencePriceUsd = null, string? ResolvedAsset = null);

public enum ScenarioCoverage { Empty, Unavailable, Partial, Complete }

public sealed record ScenarioTotals(ScenarioCoverage Coverage, decimal? ValueUsd, decimal? ValuedSubtotalUsd,
    int ValuedPositionCount, decimal? ProfitUsd, decimal? ReturnPercentage, bool HasPrecisionLimit);

public sealed record ProjectedPosition(PortfolioSimulationPosition Position, decimal? ReferenceValueUsd,
    decimal? ProjectedPriceUsd, decimal? ProjectedValueUsd, decimal? ProjectedProfitUsd,
    decimal? ProjectedReturnPercentage, decimal? ProjectedAssetWeightPercentage,
    bool ReferencePrecisionLimited, bool ProjectionPrecisionLimited);

public sealed record PortfolioProjectionOutcome(IReadOnlyList<ProjectedPosition> Positions, decimal? InvestedUsd,
    ScenarioTotals Reference, ScenarioTotals Projected, decimal? ValueChangeUsd, decimal? ValueChangePercentage,
    bool ComparisonPrecisionLimited);

public static class PortfolioSimulator
{
    public static SimulationResult<PortfolioProjectionOutcome> WithGeneralChange(
        IReadOnlyList<PortfolioSimulationPosition> positions, decimal changePercentage)
    {
        if (changePercentage < -100m)
            return SimulationResult<PortfolioProjectionOutcome>.Invalid(nameof(changePercentage), "Change cannot be below -100%.");

        return Project(positions, (position, _) =>
        {
            if (position.ReferencePriceUsd is not decimal reference)
                return (null, false);
            var price = DecimalPrecision.ApplyPercentage(reference, changePercentage);
            return (price, !price.HasValue);
        });
    }

    /// <summary>Applies one price to every position with the same case-sensitive resolved asset identifier.
    /// Unresolved positions can be priced by input index.</summary>
    public static SimulationResult<PortfolioProjectionOutcome> WithAssetPrices(
        IReadOnlyList<PortfolioSimulationPosition> positions, IReadOnlyDictionary<string, decimal> pricesByAsset,
        IReadOnlyDictionary<int, decimal>? pricesByUnresolvedPositionIndex = null)
    {
        if (pricesByAsset is null)
            return SimulationResult<PortfolioProjectionOutcome>.Invalid(nameof(pricesByAsset), "An asset price map is required.");
        var assetPrices = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var (asset, price) in pricesByAsset)
        {
            if (string.IsNullOrWhiteSpace(asset) || price < 0m || !assetPrices.TryAdd(asset, price))
                return SimulationResult<PortfolioProjectionOutcome>.Invalid(nameof(pricesByAsset),
                    "Asset identifiers must be unique and nonempty and prices nonnegative.");
        }

        if (pricesByUnresolvedPositionIndex is not null && pricesByUnresolvedPositionIndex.Any(
            price => price.Value < 0m || positions is null || price.Key < 0 || price.Key >= positions.Count ||
                positions[price.Key]?.ResolvedAsset is not null))
            return SimulationResult<PortfolioProjectionOutcome>.Invalid(nameof(pricesByUnresolvedPositionIndex),
                "Individual prices must be nonnegative and select an unresolved position by its index.");

        return Project(positions, (position, index) =>
        {
            if (position.ResolvedAsset is string asset)
                return (assetPrices.TryGetValue(asset, out var price) ? price : null, false);
            return (pricesByUnresolvedPositionIndex?.TryGetValue(index, out var individual) == true ? individual : null, false);
        });
    }

    private static SimulationResult<PortfolioProjectionOutcome> Project(IReadOnlyList<PortfolioSimulationPosition> positions,
        Func<PortfolioSimulationPosition, int, (decimal? Price, bool PrecisionLimited)> selectPrice)
    {
        if (positions is null)
            return SimulationResult<PortfolioProjectionOutcome>.Invalid(nameof(positions), "A position list is required.");

        var referenceRows = new PositionValuation[positions.Count];
        var projectedRows = new PositionValuation[positions.Count];
        var projectedPriceLimit = new bool[positions.Count];
        for (var index = 0; index < positions.Count; index++)
        {
            var position = positions[index];
            if (position is null || !position.Amounts.CanValue || position.ReferencePriceUsd is <= 0m ||
                (position.ResolvedAsset is not null && string.IsNullOrWhiteSpace(position.ResolvedAsset)))
                return SimulationResult<PortfolioProjectionOutcome>.Invalid(nameof(positions),
                    $"Position at index {index} must have positive quantity, positive capital if supplied, a positive reference price if supplied and a nonempty asset identifier if resolved.");

            var (price, precisionLimited) = selectPrice(position, index);
            referenceRows[index] = ValuePosition(position, position.ReferencePriceUsd);
            projectedRows[index] = ValuePosition(position, price);
            projectedPriceLimit[index] = precisionLimited;
        }

        var reference = PortfolioCalculator.Consolidate(referenceRows);
        var projected = PortfolioCalculator.Consolidate(projectedRows);
        var rows = new ProjectedPosition[positions.Count];
        for (var index = 0; index < positions.Count; index++)
        {
            var baseline = reference.Positions[index];
            var future = projected.Positions[index];
            rows[index] = new ProjectedPosition(positions[index], baseline.CurrentValue, future.UnitPriceUsd, future.CurrentValue,
                future.UnrealizedProfit, future.ReturnPercentage, future.AssetWeightPercentage,
                RowPrecisionLimited(baseline), projectedPriceLimit[index] || RowPrecisionLimited(future));
        }

        var difference = projected.CurrentValue - reference.CurrentValue;
        var change = FinancialArithmetic.Percentage(difference, reference.CurrentValue);
        return SimulationResult<PortfolioProjectionOutcome>.Valid(new(Array.AsReadOnly(rows), projected.TotalInvested,
            Summarize(reference, rows.Any(row => row.ReferencePrecisionLimited)),
            Summarize(projected, rows.Any(row => row.ProjectionPrecisionLimited)), difference, change,
            difference.HasValue && reference.CurrentValue is > 0m && change is null));
    }

    private static PositionValuation ValuePosition(PortfolioSimulationPosition position, decimal? price) =>
        PortfolioCalculator.ValueScenario(position.Id, position.Symbol, position.Amounts.Quantity, position.Amounts.InvestedUsd, price);

    private static bool RowPrecisionLimited(PositionValuation row) =>
        (row.AmountInvested.HasValue && (row.AveragePurchaseValue is null || (row.UnitPriceUsd.HasValue && row.ReturnPercentage is null))) ||
        (row.UnitPriceUsd.HasValue && row.CurrentValue is null);

    private static ScenarioTotals Summarize(PortfolioSummary summary, bool rowPrecisionLimited)
    {
        var coverage = summary.Positions.Count == 0 ? ScenarioCoverage.Empty
            : summary.ValuedPositionCount == 0 ? ScenarioCoverage.Unavailable
            : summary.ValuedPositionCount < summary.Positions.Count ? ScenarioCoverage.Partial : ScenarioCoverage.Complete;
        var precisionLimited = rowPrecisionLimited || (summary.TotalInvested is null && summary.Positions.All(row => row.AmountInvested.HasValue)) ||
            (summary.ValuedPositionCount > 0 && summary.ValuedSubtotal is null) ||
            (summary.CurrentValue.HasValue && summary.TotalInvested is > 0m && summary.ReturnPercentage is null);

        return new(coverage, summary.CurrentValue, summary.ValuedSubtotal, summary.ValuedPositionCount, summary.TotalProfit,
            summary.ReturnPercentage, precisionLimited);
    }
}
