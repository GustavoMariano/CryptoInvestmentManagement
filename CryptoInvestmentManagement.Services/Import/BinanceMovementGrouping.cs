using System.Collections.ObjectModel;
using CryptoInvestmentManagement.Domain.Import;
using static CryptoInvestmentManagement.Services.Import.BinanceGroupIssue;

namespace CryptoInvestmentManagement.Services.Import;

public sealed class BinanceMovementGrouping
{
    /// <summary>
    /// Groups one IMP001 stream. References, when supplied, are keyed by the one-based CSV record number.
    /// The result preserves the input sequence and represents unresolved candidates without choosing a match.
    /// </summary>
    public Task<BinanceGroupingResult> GroupAsync(IAsyncEnumerable<BinanceCsvRecord> source,
        IReadOnlyDictionary<int, BinanceMovementReference>? verifiedReferences = null,
        CancellationToken cancellationToken = default) => GroupCoreAsync(source, verifiedReferences, false, cancellationToken);

    internal Task<BinanceGroupingResult> GroupExportAsync(IAsyncEnumerable<BinanceCsvRecord> source, CancellationToken token) =>
        GroupCoreAsync(source, null, true, token);

    private async Task<BinanceGroupingResult> GroupCoreAsync(IAsyncEnumerable<BinanceCsvRecord> source,
        IReadOnlyDictionary<int, BinanceMovementReference>? verifiedReferences, bool export, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();

        var records = new List<ClassifiedBinanceMovement>();
        var buckets = new List<Bucket>();
        var referenceBuckets = new Dictionary<BinanceMovementReference, Bucket>();
        var compositionBuckets = new Dictionary<CandidateKey, Bucket>();
        var unknownAssets = new HashSet<string>(StringComparer.Ordinal);
        var invalidInventory = new HashSet<(string Account, string Asset)>();
        var unknownEvents = new HashSet<(string Account, DateTimeOffset Time)>();
        bool unattributed = false;

        await foreach (var input in source.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = input;
            if (records.Count == BinanceCsvReader.MaxRecords && !row.IsFatal)
            {
                row = new BinanceCsvRecord(row.RecordNumber, row.StartLine, null,
                    BinanceCsvIssue.RecordLimitExceeded, IsFatal: true);
            }

            var movement = row.Movement;
            // A verified operation identity does not identify the missing asset in a rejected row.
            if (movement is null)
            {
                if (export && !string.IsNullOrWhiteSpace(row.AccountHint) && !string.IsNullOrWhiteSpace(row.AssetHint))
                {
                    if (!IsFuturesAccount(row.AccountHint))
                    {
                        invalidInventory.Add((row.AccountHint, row.AssetHint));
                        if (row.TimeHint is { } time)
                            unknownEvents.Add((row.AccountHint, time));
                    }
                }
                else
                    unattributed = true;
            }
            var operation = BinanceOperationClassifier.Classify(movement);
            var record = new ClassifiedBinanceMovement(row, operation);
            var family = FamilyOf(operation);
            records.Add(record);
            Bucket bucket;
            if (!row.IsFatal && verifiedReferences is not null &&
                verifiedReferences.TryGetValue(row.RecordNumber, out var reference))
            {
                if (reference is null || string.IsNullOrWhiteSpace(reference.Scope) || string.IsNullOrWhiteSpace(reference.Id))
                    throw new ArgumentException("A verified reference requires a scope and identity.", nameof(verifiedReferences));
                if (!referenceBuckets.TryGetValue(reference, out bucket!))
                {
                    bucket = new Bucket(reference: reference);
                    referenceBuckets.Add(reference, bucket);
                    buckets.Add(bucket);
                }
            }
            else if (movement is not null && CandidateFor(movement, family, export, row.UsesExportClock) is { } key)
            {
                if (!compositionBuckets.TryGetValue(key, out bucket!))
                {
                    bucket = new Bucket(candidate: key);
                    compositionBuckets.Add(key, bucket);
                    buckets.Add(bucket);
                }
            }
            else
            {
                bucket = new Bucket();
                buckets.Add(bucket);
            }

            bucket.Records.Add(record);
            if (movement is not null && operation == BinanceOperation.Unknown)
            {
                // In an export, an unknown event affects its ledger from that event forward.
                // It is not evidence that independent, earlier operations in the same asset are ambiguous.
                if (!export)
                    unknownAssets.Add(movement.Asset);
                unknownEvents.Add((movement.Account, movement.OccurredAt));
            }
            if (row.IsFatal)
                break;
        }

        if (export)
        {
            CombineHomogeneousFills(buckets, cancellationToken);
            AttachExportFiatSettlement(buckets, cancellationToken);
            AttachExportFees(buckets, cancellationToken);
        }
        var unlinkedFees = new HashSet<(string Account, DateTimeOffset Time)>();
        foreach (var bucket in buckets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (bucket.HasReference || bucket.HasComposedFee)
                continue;
            foreach (var record in bucket.Records)
            {
                if (record.Operation == BinanceOperation.Fee && record.Source.Movement is { } fee)
                    unlinkedFees.Add((fee.Account, fee.OccurredAt));
            }
        }

        var unresolvedReferenceCandidates = new HashSet<CandidateKey>();
        foreach (var bucket in buckets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!bucket.HasReference)
                continue;
            var group = Evaluate(bucket, unattributed, unknownAssets, invalidInventory, unknownEvents, unlinkedFees, cancellationToken);
            bucket.EvaluatedGroup = group;
            if ((group.Issues & (MissingLeg | CompetingLegs | IncompatibleLegs | InvalidRecord | UnknownOperation)) == 0)
                continue;
            foreach (var record in bucket.Records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (record.Source.Movement is { } movement && CandidateFor(movement, FamilyOf(record.Operation)) is { } key)
                    unresolvedReferenceCandidates.Add(key);
            }
        }

        var groups = new List<BinanceMovementGroup>(buckets.Count);
        var assetIssues = new Dictionary<string, BinanceGroupIssue>(StringComparer.Ordinal);
        foreach (var bucket in buckets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var group = bucket.EvaluatedGroup ??
                Evaluate(bucket, unattributed, unknownAssets, invalidInventory, unknownEvents, unlinkedFees, cancellationToken);
            if (bucket.Candidate is { } candidate && unresolvedReferenceCandidates.Contains(candidate))
            {
                group = group with
                {
                    Status = BinanceGroupStatus.Ambiguous,
                    Evidence = BinanceGroupEvidence.None,
                    Issues = group.Issues | CompetingLegs
                };
            }
            groups.Add(group);
            if (group.Status == BinanceGroupStatus.OutOfScope || group.Issues == None)
                continue;
            foreach (string asset in group.Assets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                assetIssues[asset] = assetIssues.GetValueOrDefault(asset) | group.Issues;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new BinanceGroupingResult(records.AsReadOnly(), groups.AsReadOnly(),
            new ReadOnlyDictionary<string, BinanceGroupIssue>(assetIssues), unattributed);
    }

    private static void AttachExportFees(List<Bucket> buckets, CancellationToken token)
    {
        var trades = new Dictionary<(string, DateTimeOffset, bool), Bucket?>();
        var fees = new Dictionary<(string, DateTimeOffset, bool), List<Bucket>>();
        foreach (var bucket in buckets)
        {
            token.ThrowIfCancellationRequested();
            var first = bucket.Records[0];
            if (first.Source.Movement is not { Account: "Spot" } movement)
                continue;
            var key = (movement.Account, movement.OccurredAt, first.Source.UsesExportClock);
            if (bucket.Candidate is { Family: Family.Buy or Family.Sell or Family.Convert or Family.P2P or Family.FiatPurchase })
            {
                if (!trades.TryAdd(key, bucket))
                    trades[key] = null;
            }
            else if (first.Operation == BinanceOperation.Fee)
            {
                if (!fees.TryGetValue(key, out var matches))
                    fees.Add(key, matches = []);
                matches.Add(bucket);
            }
        }
        var attached = new HashSet<Bucket>();
        foreach (var (key, matchingFees) in fees)
        {
            token.ThrowIfCancellationRequested();
            if (!trades.TryGetValue(key, out var trade) || trade?.Records.Count != 2)
                continue;
            var principalAssets = trade.Records.Select(row => row.Source.Movement!.Asset).ToHashSet(StringComparer.Ordinal);
            if (matchingFees.Any(bucket => bucket.Records[0].Source.Movement is not
                { Operation: "Transaction Fee", Change: < 0m } fee ||
                matchingFees.Count > 1 && (!trade.HasHomogeneousFills || !principalAssets.Contains(fee.Asset))))
                continue;
            foreach (var fee in matchingFees)
            {
                trade.Records.Add(fee.Records[0]);
                attached.Add(fee);
            }
            trade.Records.Sort(static (left, right) => left.Source.RecordNumber.CompareTo(right.Source.RecordNumber));
            trade.HasComposedFee = true;
        }
        buckets.RemoveAll(attached.Contains);
    }

    private static void CombineHomogeneousFills(List<Bucket> buckets, CancellationToken token)
    {
        foreach (var bucket in buckets)
        {
            token.ThrowIfCancellationRequested();
            if (bucket.Records.Count <= 2 || bucket.Candidate is not { Family: Family.Buy or Family.Sell })
                continue;
            var sides = bucket.Records.GroupBy(row => (row.Operation, row.Source.Movement!.Asset)).ToArray();
            if (sides.Length != 2 || sides[0].Count() != sides[1].Count() ||
                sides[0].Key.Asset == sides[1].Key.Asset ||
                sides.Any(side => side.Any(row => !HasExpectedDirection(row.Operation, row.Source.Movement!))))
                continue;
            var combined = new List<ClassifiedBinanceMovement>(2);
            foreach (var side in sides)
            {
                var original = side.First();
                if (InventoryArithmetic.SumExact(side.Select(row => row.Source.Movement!.Change)) is not decimal amount)
                    break;
                combined.Add(original with { Source = original.Source with
                {
                    Movement = original.Source.Movement! with { Change = amount }
                } });
            }
            if (combined.Count != 2)
                continue;
            bucket.Records.Clear();
            bucket.Records.AddRange(combined);
            bucket.HasHomogeneousFills = true;
        }
    }

    private static BinanceMovementGroup Evaluate(Bucket bucket, bool unattributed, HashSet<string> unknownAssets,
        HashSet<(string Account, string Asset)> invalidInventory,
        HashSet<(string Account, DateTimeOffset Time)> unknownEvents,
        HashSet<(string Account, DateTimeOffset Time)> unlinkedFees, CancellationToken cancellationToken)
    {
        var issues = unattributed ? UnattributedInvalidRecord : None;
        var seenAssets = new HashSet<string>(StringComparer.Ordinal);
        var assets = new List<string>();
        var family = Family.Unspecified;
        WalletMovement? positive = null;
        WalletMovement? negative = null;
        int principalCount = 0;
        int outOfScope = 0;
        bool hasFee = false;
        foreach (var record in bucket.Records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (record.Source.Movement is not { } movement)
            {
                issues |= InvalidRecord;
                continue;
            }

            if (seenAssets.Add(movement.Asset))
                assets.Add(movement.Asset);
            if (movement.AccountScope == ImportAccountScope.OutOfScope || record.Operation == BinanceOperation.Futures)
            {
                outOfScope++;
                issues |= OutsideScope;
            }
            if (movement.AccountScope == ImportAccountScope.PendingReview)
                issues |= AccountPending;

            var current = FamilyOf(record.Operation);
            if (record.Operation == BinanceOperation.Unknown)
            {
                issues |= UnknownOperation;
                continue;
            }
            if (unknownAssets.Contains(movement.Asset) || invalidInventory.Contains((movement.Account, movement.Asset)) ||
                unknownEvents.Contains((movement.Account, movement.OccurredAt)))
                issues |= RelatedUnknownOperation;
            if (record.Operation is not (BinanceOperation.Fee or BinanceOperation.Futures) &&
                unlinkedFees.Contains((movement.Account, movement.OccurredAt)))
                issues |= PossibleFee;

            if (!HasExpectedDirection(record.Operation, movement))
                issues |= UnexpectedDirection;

            if (record.Operation == BinanceOperation.Fee)
            {
                hasFee = true;
                continue;
            }

            principalCount++;
            if (family == Family.Unspecified)
                family = current;
            else if (family != current)
                issues |= CompetingLegs;
            if (movement.Change > 0)
                positive = movement;
            if (movement.Change < 0)
                negative = movement;
        }

        bool needsPair = family is Family.Buy or Family.Sell or Family.Convert or Family.Transfer ||
            (bucket.HasReference || bucket.Candidate is not null) && family is (Family.P2P or Family.FiatPurchase or Family.Migration);
        if (principalCount > (needsPair ? 2 : 1))
            issues |= CompetingLegs;

        bool compatible = false;
        if (needsPair && !issues.HasFlag(CompetingLegs))
        {
            if (principalCount < 2)
                issues |= MissingLeg;
            else if (positive is null || negative is null || issues.HasFlag(UnexpectedDirection) ||
                !AreCompatible(family, positive, negative))
                issues |= IncompatibleLegs;
            else
                compatible = true;
        }

        if (hasFee)
        {
            foreach (var record in bucket.Records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (record.Operation == BinanceOperation.Fee && record.Source.Movement is { } fee &&
                    (!(bucket.HasReference || bucket.HasComposedFee && compatible) ||
                        (fee.Account != positive?.Account && fee.Account != negative?.Account)))
                    issues |= UnlinkedFee;
            }
        }

        if (family is Family.P2P or Family.FiatPurchase or Family.FiatWithdrawal or Family.Earn or Family.Reward or Family.Migration)
            issues |= OperationPending;
        if (!bucket.HasReference && !compatible && family is (Family.P2P or Family.FiatPurchase or Family.Migration))
            issues |= ReferenceRequired;

        var status = outOfScope == bucket.Records.Count ? BinanceGroupStatus.OutOfScope
            : issues.HasFlag(CompetingLegs) ? BinanceGroupStatus.Ambiguous
            : (issues & (MissingLeg | IncompatibleLegs | UnexpectedDirection)) != 0 ? BinanceGroupStatus.Incomplete
            : issues != None ? BinanceGroupStatus.Pending
            : BinanceGroupStatus.Confirmed;
        var evidence = bucket.HasReference ? BinanceGroupEvidence.VerifiedReference
            : compatible ? BinanceGroupEvidence.CompatibleLegs : BinanceGroupEvidence.None;

        return new BinanceMovementGroup(status, evidence, issues, bucket.Records.AsReadOnly(), assets.AsReadOnly(), bucket.Reference);
    }

    private static void AttachExportFiatSettlement(List<Bucket> buckets, CancellationToken token)
    {
        var candidates = new Dictionary<string, List<Bucket>>(StringComparer.Ordinal);
        foreach (var bucket in buckets)
        {
            token.ThrowIfCancellationRequested();
            foreach (var row in bucket.Records)
            {
                token.ThrowIfCancellationRequested();
                if (row is not { Operation: BinanceOperation.FiatPurchase, Source.Movement: { Account: "Spot" } leg })
                    continue;
                var remark = leg.Remark.AsSpan().Trim();
                int suffix = remark.Length;
                while (suffix > 0 && char.IsAsciiDigit(remark[suffix - 1]))
                    suffix--;
                if (suffix == 0 || remark.Length - suffix is < 20 or > 32)
                    continue;
                var reference = remark.ToString();
                if (!candidates.TryGetValue(reference, out var rows))
                    candidates.Add(reference, rows = []);
                rows.Add(bucket);
            }
        }
        foreach (var rows in candidates.Values)
        {
            token.ThrowIfCancellationRequested();
            if (rows.Count != 2 || rows.Any(bucket => bucket.Records.Count != 1 || bucket.HasReference))
                continue;
            var first = rows[0].Records[0].Source;
            var second = rows[1].Records[0].Source;
            var left = first.Movement!;
            var right = second.Movement!;
            var debit = left.Change < 0m ? left : right;
            var credit = left.Change > 0m ? left : right;
            if (first.UsesExportClock != second.UsesExportClock || debit.Change >= 0m || credit.Change <= 0m ||
                !BinanceOperationClassifier.IsFiatSettlementAsset(debit.Asset) ||
                BinanceOperationClassifier.IsFiatSettlementAsset(credit.Asset) ||
                (left.OccurredAt - right.OccurredAt).Duration() > TimeSpan.FromSeconds(30))
                continue;
            rows[0].Records.Add(rows[1].Records[0]);
            rows[1].Records.Clear();
        }
        buckets.RemoveAll(static bucket => bucket.Records.Count == 0);
    }

    private static bool AreCompatible(Family family, WalletMovement positive, WalletMovement negative)
    {
        if (family != Family.Transfer)
            return positive.Account == negative.Account && positive.Asset != negative.Asset;

        return positive.Account != negative.Account && positive.Asset == negative.Asset && positive.Change == -negative.Change &&
            SupportsTransferRoute(positive.Operation, positive.Account, negative.Account) &&
            SupportsTransferRoute(negative.Operation, positive.Account, negative.Account);
    }

    private static bool SupportsTransferRoute(string operation, string first, string second) => operation switch
    {
        "Transfer Between Spot Account and Funding Wallet" or "Transfer Between Spot and Funding" =>
            first == "Spot" && second == "Funding" || first == "Funding" && second == "Spot",
        "Transfer Between Main Account and Futures Account" or "Transfer Between Spot and UM Futures" =>
            first == "Spot" && IsFuturesAccount(second) || second == "Spot" && IsFuturesAccount(first),
        _ => true
    };

    private static bool IsFuturesAccount(string account) => account is "USD-M Futures" or "COIN-M Futures" or "Futures";

    private static bool HasExpectedDirection(BinanceOperation operation, WalletMovement movement) => operation switch
    {
        BinanceOperation.Buy or BinanceOperation.Revenue or BinanceOperation.Deposit or BinanceOperation.Reward or
            BinanceOperation.EarnYield => movement.Change > 0,
        BinanceOperation.Spend or BinanceOperation.Sold or BinanceOperation.Fee or BinanceOperation.Withdrawal or
            BinanceOperation.FiatWithdrawal => movement.Change < 0,
        BinanceOperation.Futures => true,
        _ => movement.Change != 0
    };

    private static Family FamilyOf(BinanceOperation operation) => operation switch
    {
        BinanceOperation.Buy or BinanceOperation.Spend => Family.Buy,
        BinanceOperation.Sold or BinanceOperation.Revenue => Family.Sell,
        BinanceOperation.Convert => Family.Convert,
        BinanceOperation.Transfer => Family.Transfer,
        BinanceOperation.P2P => Family.P2P,
        BinanceOperation.FiatPurchase => Family.FiatPurchase,
        BinanceOperation.FiatWithdrawal => Family.FiatWithdrawal,
        BinanceOperation.EarnPrincipal or BinanceOperation.EarnYield => Family.Earn,
        BinanceOperation.Reward => Family.Reward,
        BinanceOperation.Migration => Family.Migration,
        BinanceOperation.Deposit => Family.Deposit,
        BinanceOperation.Withdrawal => Family.Withdrawal,
        BinanceOperation.Futures => Family.Futures,
        _ => Family.Unspecified
    };

    private static CandidateKey? CandidateFor(WalletMovement movement, Family family, bool export = false, bool exportClock = false) => family switch
    {
        Family.Buy or Family.Sell => new(family, movement.OccurredAt, movement.Account, "", 0m, exportClock),
        Family.Convert => new(family, movement.OccurredAt, movement.Account, movement.Operation, 0m, exportClock),
        Family.P2P or Family.FiatPurchase when export => new(family, movement.OccurredAt, movement.Account, "", 0m, exportClock),
        Family.Transfer => new(family, movement.OccurredAt, "", movement.Asset, Math.Abs(movement.Change), exportClock),
        _ => null
    };

    private enum Family
    {
        Unspecified, Buy, Sell, Convert, Transfer, P2P, FiatPurchase, FiatWithdrawal,
        Earn, Reward, Migration, Deposit, Withdrawal, Futures
    }

    private readonly record struct CandidateKey(Family Family, DateTimeOffset Time, string Account, string Asset, decimal Quantity, bool ExportClock);

    private sealed class Bucket(BinanceMovementReference? reference = null, CandidateKey? candidate = null)
    {
        public BinanceMovementReference? Reference { get; } = reference;
        public bool HasReference => Reference is not null;
        public bool HasComposedFee { get; set; }
        public bool HasHomogeneousFills { get; set; }
        public CandidateKey? Candidate { get; } = candidate;
        public List<ClassifiedBinanceMovement> Records { get; } = [];
        public BinanceMovementGroup? EvaluatedGroup { get; set; }
    }
}
