using CryptoInvestmentManagement.Domain.Import;
using static CryptoInvestmentManagement.Services.Import.ReconstructionIssue;

namespace CryptoInvestmentManagement.Services.Import;

public sealed partial class PositionReconstructor
{
    public PositionReconstructionResult Reconstruct(BinanceGroupingResult grouping, BinanceCsvContext interval,
        PositionReconstructionEvidence evidence, CancellationToken cancellationToken = default) =>
        ReconstructCore(grouping, interval, evidence, false, cancellationToken);

    internal PositionReconstructionResult ReconstructExport(BinanceGroupingResult grouping, BinanceCsvContext interval,
        PositionReconstructionEvidence evidence, CancellationToken token) =>
        ReconstructCore(grouping, interval, evidence, true, token);

    private static PositionReconstructionResult ReconstructCore(BinanceGroupingResult grouping, BinanceCsvContext interval,
        PositionReconstructionEvidence evidence, bool export, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grouping);
        ArgumentNullException.ThrowIfNull(interval);
        ArgumentNullException.ThrowIfNull(evidence);
        cancellationToken.ThrowIfCancellationRequested();
        if (interval.TimeZone is null || interval.IntervalStart > interval.IntervalEnd ||
            interval.Coverage is not (BinanceCsvCoverage.Partial or BinanceCsvCoverage.Unknown or
                BinanceCsvCoverage.CompleteForDeclaredScope))
            throw new ArgumentException("A confirmed import interval is required.", nameof(interval));
        if (grouping.Records.Count > BinanceCsvReader.MaxRecords + 1 || grouping.Groups.Count > BinanceCsvReader.MaxRecords + 1 ||
            evidence.Coverages.Count > BinanceCsvReader.MaxRecords ||
            evidence.Operations?.Count > BinanceCsvReader.MaxRecords || evidence.Fees?.Count > BinanceCsvReader.MaxRecords)
            throw new ArgumentException("The reconstruction input exceeds the record budget.");

        var batchIssues = grouping.HasUnattributedInvalidRecord ? UnattributedInvalidRecord : None;
        var ledgers = new Dictionary<InventoryKey, Ledger>();
        var excluded = new Dictionary<InventoryKey, Ledger>();
        var earn = new Dictionary<InventoryKey, Ledger>();
        if (export)
        {
            foreach (var record in grouping.Records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (record.Source is { Movement: null, IsFatal: false, AccountHint: { } account, AssetHint: { } asset } row &&
                    !string.IsNullOrWhiteSpace(account) && !string.IsNullOrWhiteSpace(asset) && !IsFuturesAccount(account))
                {
                    var key = new InventoryKey(account, asset);
                    if (!IsCashSettlement(key))
                    {
                        if (!ledgers.TryGetValue(key, out var ledger))
                            ledgers.Add(key, ledger = new Ledger(key));
                        ledger.Invalidate(UnresolvedGroup);
                        ledger.Sources.Add(new ReconstructionSource([row.RecordNumber], BinanceGroupEvidence.None,
                            BinanceGroupIssue.InvalidRecord, null, []));
                    }
                }
            }
        }
        var work = new List<GroupWork>(grouping.Groups.Count);
        int recordCount = 0;
        foreach (var group in grouping.Groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            recordCount += group.Records.Count;
            if (recordCount > BinanceCsvReader.MaxRecords + 1)
                throw new ArgumentException("The reconstruction input exceeds the record budget.", nameof(grouping));

            var item = new GroupWork(group, work.Count, export, cancellationToken);
            if (group.Status == BinanceGroupStatus.OutOfScope)
            {
                var source = item.CreateSource();
                foreach (var key in item.Keys)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!excluded.TryGetValue(key, out var ledger))
                        excluded.Add(key, ledger = new Ledger(key) { Issues = OutsideScope });
                    ledger.Sources.Add(source);
                }
                continue;
            }
            if (item.Keys.Count == 0)
                continue;

            work.Add(item);
            foreach (var key in item.Keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ledgers.ContainsKey(key))
                    ledgers.Add(key, Open(key, interval, evidence.Coverages.GetValueOrDefault(key), export));
            }
        }

        // Opening evidence can also document an asset with no movements in the interval.
        foreach (var (key, coverage) in evidence.Coverages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ledgers.ContainsKey(key) && !excluded.ContainsKey(key))
                ledgers.Add(key, Open(key, interval, coverage, export));
        }

        work.Sort(static (a, b) =>
        {
            int timeOrder = a.Start.CompareTo(b.Start);
            if (timeOrder != 0)
                return timeOrder;
            int economicOrder = a.ExportPriority.CompareTo(b.ExportPriority);
            return economicOrder == 0 ? a.InputOrder.CompareTo(b.InputOrder) : economicOrder;
        });
        MarkUncertainOrder(work, export, cancellationToken);

        foreach (var item in work)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reasons = item.Issues | batchIssues;
            if (item.Start < interval.IntervalStart || item.End > interval.IntervalEnd)
                reasons |= CoverageUnproven;
            var ignored = BinanceGroupIssue.OperationPending | BinanceGroupIssue.ReferenceRequired | BinanceGroupIssue.AccountPending;
            bool observedSingleLeg = export && item.Group.Records.Count == 1 &&
                item.Group.Records[0] is { Source.Movement: not null,
                    Operation: BinanceOperation.Buy or BinanceOperation.FiatPurchase or BinanceOperation.P2P or
                        BinanceOperation.Convert or BinanceOperation.Sold or BinanceOperation.Spend or BinanceOperation.Revenue };
            if (observedSingleLeg)
                ignored |= BinanceGroupIssue.MissingLeg;
            if (export && item.Group.Records.Count == 1 && item.Group.Records[0].Operation == BinanceOperation.Fee)
                ignored |= BinanceGroupIssue.UnlinkedFee;
            if ((item.Group.Issues & ~ignored) != 0 || item.Group.Status == BinanceGroupStatus.Ambiguous ||
                item.Group.Status == BinanceGroupStatus.Incomplete && !observedSingleLeg)
                reasons |= UnresolvedGroup;

            if (reasons != None)
                Block(item, ledgers, reasons, cancellationToken, export);
            else
                Apply(item, evidence, ledgers, earn, export, cancellationToken);
        }

        var quantities = export && batchIssues == None ? ReadExportQuantities(grouping.Records, cancellationToken) : null;
        var sold = export ? grouping.Records.Where(row => row is
                { Operation: BinanceOperation.Sold, Source.Movement: { Account: "Spot", Change: < 0m } })
            .ToLookup(row => row.Source.Movement!.Asset, row => -row.Source.Movement!.Change, StringComparer.Ordinal) : null;
        var assets = new Dictionary<string, List<AccountInventory>>(StringComparer.Ordinal);
        foreach (var (key, ledger) in ledgers.Concat(excluded))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ledger.Issues != OutsideScope && batchIssues != None)
                ledger.Invalidate(batchIssues);
            var account = ledger.ToResult();
            if (key.Account == "Spot" && account.Status != ReconstructionStatus.OutOfScope &&
                quantities is not null && quantities.TryGetValue(key.Asset, out var observed) &&
                (observed.Quantity != account.Quantity || observed.Issue != None))
            {
                // Financial pairing can lose the cost basis without invalidating signed balance changes.
                account = account with { Quantity = observed.Quantity, CapitalUsd = null, AverageUsd = null,
                    Status = ReconstructionStatus.Pending, Issues = account.Issues | observed.Issue | HistoricalCostUnknown };
            }
            if (!assets.TryGetValue(key.Asset, out var accounts))
                assets.Add(key.Asset, accounts = []);
            accounts.Add(account);
        }
        var results = new List<ReconstructedAsset>(assets.Count);
        foreach (var (asset, accounts) in assets.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var spot = accounts.Find(account => account.Key.Account == "Spot" && account.Status != ReconstructionStatus.OutOfScope);
            var status = spot?.Status ?? (accounts.All(account => account.Status == ReconstructionStatus.OutOfScope)
                ? ReconstructionStatus.OutOfScope : ReconstructionStatus.Pending);
            var issues = spot?.Issues ?? accounts.Aggregate(None, (current, account) => current | account.Issues);
            var inventory = ledgers.GetValueOrDefault(new InventoryKey("Spot", asset));
            results.Add(new ReconstructedAsset(asset, spot?.Quantity, spot?.CapitalUsd, spot?.AverageUsd,
                status, issues, accounts.AsReadOnly())
            {
                HasVerifiedZeroFromExport = spot?.Quantity == 0m && quantities is not null &&
                    quantities.TryGetValue(asset, out var quantity) && quantity.Closed,
                HasEstimatedCost = inventory?.Estimated == true && (spot?.CapitalUsd is not null ||
                    spot?.Quantity == inventory.Quantity && inventory.KnownCapital is > 0m),
                AcquiredQuantity = inventory?.AcquiredQuantity,
                SoldQuantity = sold is null || InventoryArithmetic.SumExact(sold[asset]) is not decimal spotSales ||
                    inventory?.P2PSoldQuantity is not decimal p2pSales ? null : InventoryArithmetic.AddExact(spotSales, p2pSales),
                HistoricalOutlayUsd = inventory?.HistoricalOutlayUsd,
                KnownRemainingUsd = spot?.Quantity == inventory?.Quantity && inventory?.KnownCapital is > 0m
                    ? inventory.KnownCapital : null,
                UnpricedQuantity = spot?.Quantity == inventory?.Quantity ? inventory?.Unpriced : null
            });
        }
        var diagnostics = new List<BinanceCsvRecord>();
        if (batchIssues != None)
        {
            foreach (var record in grouping.Records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (record.Source.Issue is not null)
                    diagnostics.Add(record.Source);
            }
        }
        return new PositionReconstructionResult(results.AsReadOnly(), batchIssues, diagnostics.AsReadOnly());
    }

    private static Dictionary<string, (decimal? Quantity, ReconstructionIssue Issue, bool Closed)> ReadExportQuantities(
        IReadOnlyList<ClassifiedBinanceMovement> records, CancellationToken token)
    {
        var changes = new Dictionary<string, List<(bool ExportClock, DateTimeOffset Time, decimal Change)>>(StringComparer.Ordinal);
        var invalidAssets = new HashSet<string>(StringComparer.Ordinal);
        var unclassifiedAssets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            token.ThrowIfCancellationRequested();
            if (record.Source.Movement is { Account: "Spot" } movement &&
                !IsCashSettlement(Key(movement)) && record.Operation != BinanceOperation.Futures)
            {
                if (!changes.TryGetValue(movement.Asset, out var entries))
                    changes.Add(movement.Asset, entries = []);
                entries.Add((record.Source.UsesExportClock, movement.OccurredAt, movement.Change));
                if (record.Operation is BinanceOperation.Unknown or BinanceOperation.InvalidRecord)
                    unclassifiedAssets.Add(movement.Asset);
            }
            else if (record.Source is { Movement: null, AccountHint: "Spot", AssetHint: { } asset })
                invalidAssets.Add(asset);
        }

        var result = new Dictionary<string, (decimal? Quantity, ReconstructionIssue Issue, bool Closed)>(StringComparer.Ordinal);
        foreach (var (asset, entries) in changes)
        {
            token.ThrowIfCancellationRequested();
            var observed = invalidAssets.Contains(asset) ? (null, UnresolvedGroup, false) : SumExportQuantity(entries, token);
            result.Add(asset, (observed.Item1, observed.Item2, observed.Item3 && !unclassifiedAssets.Contains(asset)));
        }
        return result;
    }

    private static (decimal? Quantity, ReconstructionIssue Issue, bool Closed) SumExportQuantity(
        List<(bool ExportClock, DateTimeOffset Time, decimal Change)> entries, CancellationToken token)
    {
        decimal total = 0m;
        bool positiveBalanceObserved = false;
        // If two clock bases cannot be aligned, each must independently demonstrate inventory for its debits.
        var clocks = entries.GroupBy(entry => entry.ExportClock).ToArray();
        foreach (var clock in clocks)
        {
            decimal balance = 0m;
            foreach (var instant in clock.GroupBy(entry => entry.Time).OrderBy(group => group.Key))
            {
                token.ThrowIfCancellationRequested();
                // Summing simultaneous signed changes preserves multiplicity and does not assign a trade order.
                var after = InventoryArithmetic.SumExact(instant.Select(entry => entry.Change).Prepend(balance));
                if (after is null)
                    return (null, PrecisionLimit, false);
                if (after < 0m)
                    return (null, clocks.Length == 1 ? NegativeInventory : UncertainOrder, false);
                balance = after.Value;
                positiveBalanceObserved |= balance > 0m;
            }
            if (InventoryArithmetic.AddExact(total, balance) is not { } sum)
                return (null, PrecisionLimit, false);
            total = sum;
        }
        return (total, None, total == 0m && clocks.Length == 1 && positiveBalanceObserved);
    }

    private static Ledger Open(InventoryKey key, BinanceCsvContext interval, InventoryCoverage? coverage, bool export)
    {
        var ledger = new Ledger(key);
        if (IsFuturesAccount(key.Account))
        {
            ledger.Issues = OutsideScope;
            return ledger;
        }
        if (key.Account != "Spot")
            ledger.Issues |= AccountPending;
        if (export)
        {
            // Start the observed CSV subtotal. An unmatched debit still fails instead of borrowing opening holdings.
            ledger.Quantity = 0m;
            ledger.Capital = 0m;
            ledger.AcquiredQuantity = 0m;
            ledger.HistoricalOutlayUsd = 0m;
            ledger.KnownCapital = 0m;
            ledger.Unpriced = 0m;
            return ledger;
        }
        if (!Proven(coverage?.IntervalSource))
        {
            ledger.Issues |= CoverageUnproven;
            return ledger;
        }
        if (coverage!.Opening is { } opening)
        {
            if (coverage.ZeroFromInception is not null || !Proven(opening.Source) || opening.At != interval.IntervalStart ||
                opening.Quantity < 0m || opening.CapitalUsd < 0m ||
                opening.Quantity == 0m && opening.CapitalUsd is > 0m)
                ledger.Issues |= InvalidEvidence | OpeningUnproven;
            else
            {
                ledger.Quantity = opening.Quantity;
                ledger.Capital = opening.CapitalUsd;
                if (ledger.Capital is null)
                    ledger.Issues |= OpeningCostUnknown;
                ledger.AddOpeningSource(coverage.IntervalSource, opening.Source);
            }
        }
        else if (coverage.ZeroFromInception is { } inception && Proven(inception))
        {
            ledger.Quantity = 0m;
            ledger.Capital = 0m;
            ledger.AddOpeningSource(coverage.IntervalSource, inception);
        }
        else
            ledger.Issues |= OpeningUnproven;
        return ledger;
    }

    private static void MarkUncertainOrder(List<GroupWork> work, bool export, CancellationToken token)
    {
        var byInventory = new Dictionary<InventoryKey, List<GroupWork>>();
        foreach (var item in work)
        {
            token.ThrowIfCancellationRequested();
            foreach (var key in item.Keys)
            {
                token.ThrowIfCancellationRequested();
                if (!byInventory.TryGetValue(key, out var entries))
                    byInventory.Add(key, entries = []);
                entries.Add(item);
            }
        }
        foreach (var (key, entries) in byInventory)
        {
            if (export && entries.Exists(item => item.UsesExportClock) && entries.Exists(item => !item.UsesExportClock))
            {
                foreach (var item in entries)
                {
                    token.ThrowIfCancellationRequested();
                    item.Issues |= UncertainOrder;
                }
                continue;
            }
            for (int first = 0; first < entries.Count;)
            {
                token.ThrowIfCancellationRequested();
                int last = first + 1;
                var end = entries[first].End;
                bool hasDebit = entries[first].DebitedKeys.Contains(key);
                var initialWithdrawal = export ? StandaloneWithdrawal(entries[first], key) : null;
                bool identicalWithdrawals = initialWithdrawal.HasValue;
                while (last < entries.Count && entries[last].Start <= end)
                {
                    token.ThrowIfCancellationRequested();
                    var next = entries[last++];
                    if (next.End > end)
                        end = next.End;
                    hasDebit |= next.DebitedKeys.Contains(key);
                    identicalWithdrawals &= initialWithdrawal == StandaloneWithdrawal(next, key);
                }
                bool onlyEarnOverlap = export && entries[first].Start == end &&
                    entries.GetRange(first, last - first).Count(item => item.ExportPriority == 0) <= 1;
                if (hasDebit && last - first > 1 && !identicalWithdrawals && !onlyEarnOverlap)
                {
                    for (int i = first; i < last; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        entries[i].Issues |= UncertainOrder;
                    }
                }
                first = last;
            }
        }
    }

    private static decimal? StandaloneWithdrawal(GroupWork item, InventoryKey key) =>
        item.Group.Records.Count == 1 && item.Group.Records[0] is
            { Operation: BinanceOperation.Withdrawal, Source.Movement: { } movement } && Key(movement) == key
            ? movement.Change : null;

    private static void Block(GroupWork item, Dictionary<InventoryKey, Ledger> ledgers,
        ReconstructionIssue issues, CancellationToken token, bool retainBalance = false)
    {
        var source = item.CreateSource(issues);
        foreach (var key in item.Keys)
        {
            token.ThrowIfCancellationRequested();
            var ledger = ledgers[key];
            var available = ledger.Quantity;
            ledger.Invalidate(issues);
            if (retainBalance && !issues.HasFlag(UnattributedInvalidRecord) && available is decimal before &&
                item.Changes.GetValueOrDefault(key) is decimal delta && InventoryArithmetic.AddExact(before, delta) is >= 0m and decimal after)
            {
                ledger.Quantity = after;
                if (after == 0m)
                {
                    ledger.Capital = 0m;
                    ledger.Estimated = false;
                    ledger.KnownCapital = 0m;
                    ledger.Unpriced = 0m;
                }
                else if (item.AcquisitionKeys.Contains(key) && item.DebitedKeys.Contains(key))
                {
                    ledger.KnownCapital = 0m;
                    ledger.Unpriced = after;
                }
                else if (delta < 0m)
                    TrackDebit(ledger, before, -delta);
                else if (delta > 0m)
                    TrackCredit(ledger, 0m, delta);
            }
            if (item.AcquisitionKeys.Contains(key))
            {
                ledgers[key].AcquiredQuantity = null;
                ledgers[key].HistoricalOutlayUsd = null;
            }
            ledgers[key].Sources.Add(source);
        }
    }

    private static bool Proven(LocalImportEvidence? source) => source is not null && !string.IsNullOrWhiteSpace(source.Reference);

    private static bool IsFuturesAccount(string account) => account is "USD-M Futures" or "COIN-M Futures" or "Futures";

    private static InventoryKey Key(WalletMovement movement) => new(movement.Account, movement.Asset);

    private static bool IsCashSettlement(InventoryKey key) =>
        key.Account == "Spot" && BinanceOperationClassifier.IsFiatSettlementAsset(key.Asset);

    private sealed class Ledger(InventoryKey key)
    {
        public decimal? Quantity { get; set; }
        public decimal? Capital { get; set; }
        public bool Estimated { get; set; }
        public decimal? AcquiredQuantity { get; set; }
        public decimal? HistoricalOutlayUsd { get; set; }
        public decimal? P2PSoldQuantity { get; set; } = 0m;
        public decimal? KnownCapital { get; set; }
        public decimal? Unpriced { get; set; }
        public ReconstructionIssue Issues { get; set; }
        public List<ReconstructionSource> Sources { get; } = [];

        public void AddOpeningSource(LocalImportEvidence interval, LocalImportEvidence opening) =>
            Sources.Add(new ReconstructionSource([], BinanceGroupEvidence.None, BinanceGroupIssue.None, null, [interval, opening]));

        public void Invalidate(ReconstructionIssue issues)
        {
            Quantity = null;
            Capital = null;
            Issues |= issues;
        }

        public AccountInventory ToResult()
        {
            decimal? average = Quantity is > 0m && Capital is decimal capital
                ? InventoryArithmetic.Average(capital, Quantity.Value) : null;
            if (average is null && Quantity is > 0m && Capital.HasValue)
                Issues |= PrecisionLimit;
            var status = Issues.HasFlag(OutsideScope) ? ReconstructionStatus.OutOfScope :
                Issues == None && Quantity.HasValue && Capital.HasValue ? ReconstructionStatus.Eligible : ReconstructionStatus.Pending;
            return new AccountInventory(key, Quantity, Capital, average, status, Issues, Sources.AsReadOnly());
        }
    }

    private sealed class GroupWork
    {
        public GroupWork(BinanceMovementGroup group, int inputOrder, bool export, CancellationToken token)
        {
            Group = group;
            InputOrder = inputOrder;
            ExportPriority = export && group.Records[0] is
                { Operation: BinanceOperation.EarnPrincipal, Source.Movement: { } principal }
                    ? principal.Change > 0m ? -1 : 1 : 0;
            UsesExportClock = group.Records[0].Source.UsesExportClock;
            foreach (var record in group.Records)
            {
                token.ThrowIfCancellationRequested();
                RecordNumbers.Add(record.Source.RecordNumber);
                if (record.Source.Movement is not { } movement)
                    continue;
                var key = Key(movement);
                if (!export || !IsCashSettlement(key))
                {
                    Keys.Add(key);
                    Changes[key] = Changes.GetValueOrDefault(key, 0m) is decimal prior
                        ? InventoryArithmetic.AddExact(prior, movement.Change) : null;
                    if (movement.Change < 0m)
                        DebitedKeys.Add(key);
                    if (movement.Change > 0m && record.Operation is BinanceOperation.Buy or BinanceOperation.Convert or
                        BinanceOperation.FiatPurchase or BinanceOperation.P2P or BinanceOperation.Unknown)
                        AcquisitionKeys.Add(key);
                }
                if (movement.OccurredAt < Start)
                    Start = movement.OccurredAt;
                if (movement.OccurredAt > End)
                    End = movement.OccurredAt;
            }
        }

        public BinanceMovementGroup Group { get; }
        public int InputOrder { get; }
        public int ExportPriority { get; }
        public bool UsesExportClock { get; }
        public DateTimeOffset Start { get; } = DateTimeOffset.MaxValue;
        public DateTimeOffset End { get; } = DateTimeOffset.MinValue;
        public HashSet<InventoryKey> Keys { get; } = [];
        public HashSet<InventoryKey> DebitedKeys { get; } = [];
        public HashSet<InventoryKey> AcquisitionKeys { get; } = [];
        public Dictionary<InventoryKey, decimal?> Changes { get; } = [];
        public List<int> RecordNumbers { get; } = [];
        public List<LocalImportEvidence> LocalSources { get; } = [];
        public ReconstructionIssue Issues { get; set; }

        public ReconstructionSource CreateSource(ReconstructionIssue issues = ReconstructionIssue.None) =>
            new(RecordNumbers.AsReadOnly(), Group.Evidence, Group.Issues, Group.Reference, LocalSources.AsReadOnly())
            { FinancialIssues = issues };
    }
}
