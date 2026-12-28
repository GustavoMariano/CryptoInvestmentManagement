namespace CryptoInvestmentManagement.Domain.Coins;

/// <summary>Acquisitions and sales observed in the selected export, with the quality of the remaining cost.</summary>
public sealed record PositionAcquisition(decimal? AcquiredQuantity, decimal? SoldQuantity, decimal? OutlayUsd,
    bool Estimated, string Source, decimal? KnownRemainingUsd = null, decimal? UnpricedQuantity = null);
