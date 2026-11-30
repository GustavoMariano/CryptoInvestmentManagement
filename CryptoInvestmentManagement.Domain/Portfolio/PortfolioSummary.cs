namespace CryptoInvestmentManagement.Domain.Portfolio;

public sealed record PortfolioSummary(
    IReadOnlyList<PositionValuation> Positions,
    decimal? TotalInvested,
    decimal? CurrentValue,
    decimal? ValuedSubtotal,
    decimal? TotalProfit,
    decimal? ReturnPercentage,
    decimal? TotalLegacyTarget,
    int ValuedPositionCount);
