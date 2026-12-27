using CryptoInvestmentManagement.Domain.Import;
using static CryptoInvestmentManagement.Services.Import.ReconstructionIssue;

namespace CryptoInvestmentManagement.Services.Import;

public sealed partial class PositionReconstructor
{
    public PositionReconstructionResult Reconstruct(BinanceGroupingResult grouping, BinanceCsvContext interval,
        PositionReconstructionEvidence evidence, CancellationToken cancellationToken = default)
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
        var work = new List<GroupWork>(grouping.Groups.Count);
        int recordCount = 0;
        foreach (var group in grouping.Groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            recordCount += group.Records.Count;
            if (recordCount > BinanceCsvReader.MaxRecords + 1)
                throw new ArgumentException("The reconstruction input exceeds the record budget.", nameof(grouping));

            var item = new GroupWork(group, work.Count, cancellationToken);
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
                    ledgers.Add(key, Open(key, interval, evidence.Coverages.GetValueOrDefault(key)));
            }
        }

        // Opening evidence can also document an asset with no movements in the interval.
        foreach (var (key, coverage) in evidence.Coverages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ledgers.ContainsKey(key) && !excluded.ContainsKey(key))
                ledgers.Add(key, Open(key, interval, coverage));
        }

        work.Sort(static (a, b) =>
        {
            int timeOrder = a.Start.CompareTo(b.Start);
            return timeOrder == 0 ? a.InputOrder.CompareTo(b.InputOrder) : timeOrder;
        });
        MarkUncertainOrder(work, cancellationToken);

        foreach (var item in work)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reasons = item.Issues | batchIssues;
            if (item.Start < interval.IntervalStart || item.End > interval.IntervalEnd)
                reasons |= CoverageUnproven;
            if ((item.Group.Issues & ~(BinanceGroupIssue.OperationPending | BinanceGroupIssue.ReferenceRequired |
                BinanceGroupIssue.AccountPending)) != 0 ||
                item.Group.Status is BinanceGroupStatus.Ambiguous or BinanceGroupStatus.Incomplete)
                reasons |= UnresolvedGroup;

            if (reasons != None)
                Block(item, ledgers, reasons, cancellationToken);
            else
                Apply(item, evidence, ledgers, cancellationToken);
        }

        var assets = new Dictionary<string, List<AccountInventory>>(StringComparer.Ordinal);
        foreach (var (key, ledger) in ledgers.Concat(excluded))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ledger.Issues != OutsideScope && batchIssues != None)
                ledger.Invalidate(batchIssues);
            var account = ledger.ToResult();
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
            results.Add(new ReconstructedAsset(asset, spot?.Quantity, spot?.CapitalUsd, spot?.AverageUsd,
                status, issues, accounts.AsReadOnly()));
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

    private static Ledger Open(InventoryKey key, BinanceCsvContext interval, InventoryCoverage? coverage)
    {
        var ledger = new Ledger(key);
        if (IsFuturesAccount(key.Account))
        {
            ledger.Issues = OutsideScope;
            return ledger;
        }
        if (key.Account != "Spot")
            ledger.Issues |= AccountPending;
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

    private static void MarkUncertainOrder(List<GroupWork> work, CancellationToken token)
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
            for (int first = 0; first < entries.Count;)
            {
                token.ThrowIfCancellationRequested();
                int last = first + 1;
                var end = entries[first].End;
                bool hasDebit = entries[first].DebitedKeys.Contains(key);
                while (last < entries.Count && entries[last].Start <= end)
                {
                    token.ThrowIfCancellationRequested();
                    var next = entries[last++];
                    if (next.End > end)
                        end = next.End;
                    hasDebit |= next.DebitedKeys.Contains(key);
                }
                if (hasDebit && last - first > 1)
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

    private static void Block(GroupWork item, Dictionary<InventoryKey, Ledger> ledgers,
        ReconstructionIssue issues, CancellationToken token)
    {
        var source = item.CreateSource();
        foreach (var key in item.Keys)
        {
            token.ThrowIfCancellationRequested();
            ledgers[key].Invalidate(issues);
            ledgers[key].Sources.Add(source);
        }
    }

    private static bool Proven(LocalImportEvidence? source) => source is not null && !string.IsNullOrWhiteSpace(source.Reference);

    private static bool IsFuturesAccount(string account) => account is "USD-M Futures" or "COIN-M Futures" or "Futures";

    private static InventoryKey Key(WalletMovement movement) => new(movement.Account, movement.Asset);

    private sealed class Ledger(InventoryKey key)
    {
        public decimal? Quantity { get; set; }
        public decimal? Capital { get; set; }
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
        public GroupWork(BinanceMovementGroup group, int inputOrder, CancellationToken token)
        {
            Group = group;
            InputOrder = inputOrder;
            foreach (var record in group.Records)
            {
                token.ThrowIfCancellationRequested();
                RecordNumbers.Add(record.Source.RecordNumber);
                if (record.Source.Movement is not { } movement)
                    continue;
                var key = Key(movement);
                Keys.Add(key);
                if (movement.Change < 0m)
                    DebitedKeys.Add(key);
                if (movement.OccurredAt < Start)
                    Start = movement.OccurredAt;
                if (movement.OccurredAt > End)
                    End = movement.OccurredAt;
            }
        }

        public BinanceMovementGroup Group { get; }
        public int InputOrder { get; }
        public DateTimeOffset Start { get; } = DateTimeOffset.MaxValue;
        public DateTimeOffset End { get; } = DateTimeOffset.MinValue;
        public HashSet<InventoryKey> Keys { get; } = [];
        public HashSet<InventoryKey> DebitedKeys { get; } = [];
        public List<int> RecordNumbers { get; } = [];
        public List<LocalImportEvidence> LocalSources { get; } = [];
        public ReconstructionIssue Issues { get; set; }

        public ReconstructionSource CreateSource() =>
            new(RecordNumbers.AsReadOnly(), Group.Evidence, Group.Issues, Group.Reference, LocalSources.AsReadOnly());
    }
}
