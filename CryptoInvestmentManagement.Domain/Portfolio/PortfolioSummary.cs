namespace CryptoInvestmentManagement.Domain.Portfolio;

public sealed record PortfolioSummary(
    IReadOnlyList<PositionValuation> Positions,
    decimal? TotalInvested,
    decimal? CurrentValue,
    decimal? ValuedSubtotal,
    decimal? TotalProfit,
    decimal? ReturnPercentage,
    decimal? TotalLegacyTarget,
    int ValuedPositionCount)
{
    public PortfolioConsolidation Consolidated { get; init; } = new(null, null, null, null, 0, 0, false);
}

/// <summary>Available totals. Complete-only fields on PortfolioSummary serve historical and scenario consumers.</summary>
public sealed record PortfolioConsolidation(decimal? Invested, decimal? Value, decimal? Profit, decimal? Return,
    int CostCount, int MatchedCount, bool HasEstimatedCost);
