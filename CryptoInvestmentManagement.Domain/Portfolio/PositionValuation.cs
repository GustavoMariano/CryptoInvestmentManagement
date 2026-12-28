namespace CryptoInvestmentManagement.Domain.Portfolio;

public sealed record PositionValuation(
    int Id,
    string? Symbol,
    decimal Quantity,
    decimal? AmountInvested,
    decimal TargetProfitPrice,
    decimal? AveragePurchaseValue,
    decimal? UnitPriceUsd,
    decimal? CurrentValue,
    decimal? UnrealizedProfit,
    decimal? ReturnPercentage)
{
    public decimal? AssetWeightPercentage { get; init; }
    public decimal? InvestedWeightPercentage { get; init; }
    public Coins.PositionAcquisition? Acquisition { get; init; }
}
