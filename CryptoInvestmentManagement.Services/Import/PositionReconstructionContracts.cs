namespace CryptoInvestmentManagement.Services.Import;

public readonly record struct InventoryKey(string Account, string Asset);

/// <summary>An opaque reference to evidence already available to the caller. No lookup is performed.</summary>
public sealed record LocalImportEvidence(string Reference)
{
    public override string ToString() => nameof(LocalImportEvidence);
}

public sealed record InventoryOpening(DateTimeOffset At, decimal Quantity, decimal? CapitalUsd, LocalImportEvidence Source);

/// <summary>Coverage evidence applies to this inventory and the exact interval passed to the reconstructor.</summary>
public sealed record InventoryCoverage(LocalImportEvidence IntervalSource,
    InventoryOpening? Opening = null, LocalImportEvidence? ZeroFromInception = null);

/// <summary>Total historical USD, for the principal operation or for one specific fee leg.</summary>
public sealed record HistoricUsdAmount(decimal Amount, LocalImportEvidence Source, bool Estimated = false);

public enum HistoricalTradeSide { Purchase, Sale }

public sealed record HistoricalOperationEvidence(HistoricUsdAmount? Principal = null,
    LocalImportEvidence? Continuity = null, LocalImportEvidence? ExternalSettlement = null,
    HistoricalTradeSide? P2PSide = null);

/// <summary>Operation evidence is keyed by the first logical record of the group. Fee evidence is keyed by its own record.</summary>
public sealed record PositionReconstructionEvidence(
    IReadOnlyDictionary<InventoryKey, InventoryCoverage> Coverages,
    IReadOnlyDictionary<int, HistoricalOperationEvidence>? Operations = null,
    IReadOnlyDictionary<int, HistoricUsdAmount>? Fees = null);

public enum ReconstructionStatus { Eligible, Pending, OutOfScope }

[Flags]
public enum ReconstructionIssue
{
    None = 0,
    CoverageUnproven = 1 << 0,
    OpeningUnproven = 1 << 1,
    OpeningCostUnknown = 1 << 2,
    InvalidEvidence = 1 << 3,
    UnresolvedGroup = 1 << 4,
    UnattributedInvalidRecord = 1 << 5,
    AccountPending = 1 << 6,
    HistoricalCostUnknown = 1 << 7,
    FeeValueUnknown = 1 << 8,
    ContinuityUnproven = 1 << 9,
    SettlementUnproven = 1 << 10,
    NegativeInventory = 1 << 11,
    PrecisionLimit = 1 << 12,
    UncertainOrder = 1 << 13,
    RelatedInventoryPending = 1 << 14,
    OutsideScope = 1 << 15,
    UnsupportedOperation = 1 << 16
}

public sealed record ReconstructionSource(IReadOnlyList<int> RecordNumbers, BinanceGroupEvidence GroupEvidence,
    BinanceGroupIssue GroupIssues, BinanceMovementReference? GroupReference, IReadOnlyList<LocalImportEvidence> LocalEvidence)
{
    public ReconstructionIssue FinancialIssues { get; init; }
}

public sealed record AccountInventory(InventoryKey Key, decimal? Quantity, decimal? CapitalUsd, decimal? AverageUsd,
    ReconstructionStatus Status, ReconstructionIssue Issues, IReadOnlyList<ReconstructionSource> Sources);

/// <summary>The financial values refer to Spot. Other accounts remain separately visible.</summary>
public sealed record ReconstructedAsset(string Asset, decimal? Quantity, decimal? CapitalUsd, decimal? AverageUsd,
    ReconstructionStatus Status, ReconstructionIssue Issues, IReadOnlyList<AccountInventory> Accounts)
{
    public bool HasVerifiedZeroFromExport { get; init; }
    public bool HasEstimatedCost { get; init; }
    public decimal? AcquiredQuantity { get; init; }
    public decimal? SoldQuantity { get; init; }
    public decimal? HistoricalOutlayUsd { get; init; }
    public decimal? KnownRemainingUsd { get; init; }
    public decimal? UnpricedQuantity { get; init; }
}

public sealed record PositionReconstructionResult(IReadOnlyList<ReconstructedAsset> Assets,
    ReconstructionIssue BatchIssues, IReadOnlyList<BinanceCsvRecord> BatchDiagnostics);
