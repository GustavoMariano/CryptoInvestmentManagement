namespace CryptoInvestmentManagement.Services.Import;

public enum BinanceOperation
{
    InvalidRecord, Unknown, Buy, Spend, Sold, Revenue, Convert, Fee, Deposit, Withdrawal,
    Transfer, P2P, FiatPurchase, FiatWithdrawal, EarnPrincipal, EarnYield, Reward, Migration, Futures, AssetRecovery
}

public enum BinanceGroupStatus { Confirmed, Ambiguous, Incomplete, Pending, OutOfScope }
public enum BinanceGroupEvidence { None, CompatibleLegs, VerifiedReference }

[Flags]
public enum BinanceGroupIssue
{
    None = 0,
    MissingLeg = 1 << 0,
    CompetingLegs = 1 << 1,
    IncompatibleLegs = 1 << 2,
    UnexpectedDirection = 1 << 3,
    UnlinkedFee = 1 << 4,
    PossibleFee = 1 << 5,
    UnknownOperation = 1 << 6,
    RelatedUnknownOperation = 1 << 7,
    InvalidRecord = 1 << 8,
    UnattributedInvalidRecord = 1 << 9,
    AccountPending = 1 << 10,
    OutsideScope = 1 << 11,
    OperationPending = 1 << 12,
    ReferenceRequired = 1 << 13
}

/// <summary>
/// A caller-verified operation identity. Scope identifies the source namespace in which Id is unique.
/// Supply only independently verified identities. The CSV Remark is free text.
/// </summary>
public sealed record BinanceMovementReference(string Scope, string Id)
{
    public override string ToString() => nameof(BinanceMovementReference);
}

public sealed record ClassifiedBinanceMovement(BinanceCsvRecord Source, BinanceOperation Operation);

public sealed record BinanceMovementGroup(
    BinanceGroupStatus Status, BinanceGroupEvidence Evidence, BinanceGroupIssue Issues,
    IReadOnlyList<ClassifiedBinanceMovement> Records, IReadOnlyList<string> Assets,
    BinanceMovementReference? Reference);

public sealed record BinanceGroupingResult(
    IReadOnlyList<ClassifiedBinanceMovement> Records,
    IReadOnlyList<BinanceMovementGroup> Groups,
    IReadOnlyDictionary<string, BinanceGroupIssue> AssetIssues,
    bool HasUnattributedInvalidRecord);
