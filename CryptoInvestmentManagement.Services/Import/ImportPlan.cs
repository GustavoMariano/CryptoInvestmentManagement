using System.Collections.Immutable;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.MarketData;

namespace CryptoInvestmentManagement.Services.Import;

public enum ImportAction { Preserve, Add, Replace, Consolidate, Remove }
public enum ImportQuoteMode { AutomaticAllowed, ManualOnly }
public enum GoalReviewDecision { KeepAssociation, MoveToSurvivor }
public enum ImportGoalImpactKind { KeepAssociation, EvaluationMayChange, RetainFormerPositionId, MoveToSurvivor, ReviewRequired }

[Flags]
public enum ImportPlanIssue
{
    None = 0, AbsentFromSource = 1, ReconstructionPending = 2, AmbiguousSymbol = 4, UnsupportedPositionValues = 8,
    ScopeMatchRequired = 16, MultiplePositions = 32, SurvivorRequired = 64, GoalReviewRequired = 128,
    IncompatibleGoalReview = 256, ValuesUnchanged = 512, NoLocalPositionToRemove = 1024,
    AlreadyImported = 2048, OverlappingImport = 4096, InvalidCorrection = 8192
}

public sealed record ImportAssetSelection(bool Selected = true, bool ConfirmScopeMatch = false, int? SurvivorId = null,
    ImmutableDictionary<Guid, GoalReviewDecision>? GoalReviews = null);

public sealed record ImportPositionValues(decimal? Quantity, decimal? CapitalUsd, decimal? AverageUsd);
public sealed record ImportPositionBefore(ImportWalletPosition Position, ImportPositionValues Values);
public sealed record ImportGoalImpact(FinancialGoal Goal, ImportGoalImpactKind Kind, int? ProposedPositionId);

public sealed record ImportAssetPlan(string Asset, ImportAction Action, bool Selected, bool FinanciallyEligible,
    ImportPlanIssue Issues, ReconstructionIssue ReconstructionIssues, LocalMarketSupport MarketSupport, ImportQuoteMode QuoteMode,
    ImmutableArray<ImportPositionBefore> BeforePositions, ImportPositionValues Before, ImportPositionValues Reconstructed,
    ImportPositionValues After, int? SurvivingPositionId, ImmutableArray<int> RemovedPositionIds,
    ImmutableArray<ImportGoalImpact> GoalImpacts)
{
    public bool AllowsAutomaticQuotes => QuoteMode == ImportQuoteMode.AutomaticAllowed;
    public bool AllowsApiDependentFeatures => AllowsAutomaticQuotes;
    public bool RequiresSeparateRemovalConfirmation => Action == ImportAction.Remove;
}

public sealed record ImportSourceIdentity(string Sha256, string AccountScope, string TimeZoneId,
    DateTimeOffset IntervalStart, DateTimeOffset IntervalEnd, BinanceCsvCoverage Coverage);

public sealed record ImportEvidenceRecord(int Record, int Line, int GroupRecord, string? Asset,
    BinanceOperation Operation, BinanceGroupStatus GroupStatus, BinanceGroupIssue GroupIssues);

public sealed class PreparedImport
{
    internal PreparedImport(ImportSourceIdentity source, string evidenceDigest, PositionReconstructionResult reconstruction,
        ImmutableHashSet<string> observedAssets, ImmutableHashSet<string> observedSpotAssets,
        ImmutableArray<ImportEvidenceRecord> evidenceRecords)
    {
        Source = source;
        EvidenceDigest = evidenceDigest;
        Reconstruction = reconstruction;
        ObservedAssets = observedAssets;
        ObservedSpotAssets = observedSpotAssets;
        EvidenceRecords = evidenceRecords;
    }

    public ImportSourceIdentity Source { get; }
    public string EvidenceDigest { get; }
    public ImmutableArray<ImportEvidenceRecord> EvidenceRecords { get; }
    internal PositionReconstructionResult Reconstruction { get; }
    internal ImmutableHashSet<string> ObservedAssets { get; }
    internal ImmutableHashSet<string> ObservedSpotAssets { get; }
}

public sealed class ImportPlan
{
    internal ImportPlan(PreparedImport prepared, ImportWalletRevision revision, ImmutableArray<ImportAssetPlan> assets,
        ImmutableArray<FinancialGoal> portfolioGoals, ImmutableArray<BinanceCsvRecord> diagnostics, Guid? correctsBatch)
    {
        Source = prepared.Source;
        EvidenceDigest = prepared.EvidenceDigest;
        BatchIssues = prepared.Reconstruction.BatchIssues;
        WalletRevision = revision;
        Assets = assets;
        PortfolioGoals = portfolioGoals;
        BatchDiagnostics = diagnostics;
        CorrectsBatch = correctsBatch;
    }

    public Guid Id { get; } = Guid.NewGuid();
    public int RulesVersion { get; } = 1;
    public ImportSourceIdentity Source { get; }
    public string EvidenceDigest { get; }
    public ImportWalletRevision WalletRevision { get; }
    public ReconstructionIssue BatchIssues { get; }
    public ImmutableArray<ImportAssetPlan> Assets { get; }
    public ImmutableArray<FinancialGoal> PortfolioGoals { get; }
    public ImmutableArray<BinanceCsvRecord> BatchDiagnostics { get; }
    public Guid? CorrectsBatch { get; }
}

public sealed record ImportConfirmation(Guid PlanId, bool ConfirmSelectedChanges, ImmutableArray<int> ConfirmedRemovals);

public enum ImportApprovalStatus
{
    Approved, ConfirmationRequired, NoSelectedChanges, BlockedSelection, RemovalConfirmationRequired,
    WalletChanged, EvidenceChanged, QuotePolicyChanged
}

public sealed class ImportApproval
{
    internal ImportApproval(ImportPlan plan, ImportConfirmation confirmation)
    {
        Plan = plan;
        Confirmation = confirmation;
    }
    public ImportPlan Plan { get; }
    internal ImportConfirmation Confirmation { get; }
}

public sealed record ImportApprovalResult(ImportApprovalStatus Status, ImportApproval? Approval = null);
