using CryptoInvestmentManagement.Domain.Import;
using static CryptoInvestmentManagement.Services.Import.ReconstructionIssue;

namespace CryptoInvestmentManagement.Services.Import;

public sealed partial class PositionReconstructor
{
    private static void Apply(GroupWork item, PositionReconstructionEvidence evidence,
        Dictionary<InventoryKey, Ledger> ledgers, Dictionary<InventoryKey, Ledger> earn, bool export, CancellationToken token)
    {
        var historical = evidence.Operations?.GetValueOrDefault(item.RecordNumbers[0]);
        WalletMovement? received = null;
        WalletMovement? spent = null;
        var fees = new List<ClassifiedBinanceMovement>();
        var operation = BinanceOperation.InvalidRecord;
        foreach (var record in item.Group.Records)
        {
            token.ThrowIfCancellationRequested();
            if (record.Source.Movement is not { } movement)
                continue;
            if (record.Operation == BinanceOperation.Fee)
            {
                fees.Add(record);
                continue;
            }
            if (operation == BinanceOperation.InvalidRecord)
                operation = record.Operation;
            if (movement.Change > 0m)
                received = movement;
            else
                spent = movement;
        }

        bool transfer = operation == BinanceOperation.Transfer;
        bool migration = operation == BinanceOperation.Migration;
        bool carry = transfer || migration;
        bool accountPending = item.Group.Issues.HasFlag(BinanceGroupIssue.AccountPending) ||
            item.Keys.Any(key => key.Account != "Spot");
        if (export && operation == BinanceOperation.EarnPrincipal && (received ?? spent) is { Account: "Spot" } earnLeg)
        {
            ApplyEarnPrincipal(item, earnLeg, ledgers[Key(earnLeg)], earn);
            return;
        }
        bool earnYield = export && operation == BinanceOperation.EarnYield && received?.Account == "Spot";
        if ((accountPending && !transfer && !earnYield) ||
            operation == BinanceOperation.EarnPrincipal || operation == BinanceOperation.EarnYield && !earnYield)
        {
            Block(item, ledgers, AccountPending, token);
            return;
        }
        if (export && operation == BinanceOperation.InvalidRecord && fees.Count == 1 &&
            fees[0].Source.Movement is { Change: < 0m } loneFee)
        {
            if (ledgers.TryGetValue(Key(loneFee), out var ledger))
            {
                var after = Debit(ledger, -loneFee.Change, export);
                TrackDebit(ledger, ledger.Quantity, -loneFee.Change);
                ledger.Quantity = after.Quantity;
                ledger.Capital = after.Capital;
                ledger.Issues |= after.Issues;
                ledger.Sources.Add(item.CreateSource());
            }
            return;
        }
        if (operation is BinanceOperation.Unknown or BinanceOperation.InvalidRecord or BinanceOperation.Fee or BinanceOperation.Futures)
        {
            Block(item, ledgers, UnsupportedOperation, token);
            return;
        }
        if (operation == BinanceOperation.AssetRecovery && (!export || received is not null))
        {
            Block(item, ledgers, HistoricalCostUnknown, token);
            return;
        }

        var issues = accountPending && !earnYield ? AccountPending : None;
        bool sale = operation is BinanceOperation.Sold or BinanceOperation.Revenue;
        bool external = false;
        if (operation is (BinanceOperation.P2P or BinanceOperation.FiatPurchase) && (received is null || spent is null))
        {
            if (!(export && received is not null && historical?.Principal is not null) &&
                (!Proven(historical?.ExternalSettlement) || operation == BinanceOperation.FiatPurchase && received is null))
                issues |= SettlementUnproven;
            else if (historical?.ExternalSettlement is { } settlement)
                item.LocalSources.Add(settlement);
            external = true;
        }
        if (operation == BinanceOperation.P2P)
        {
            var side = external ? received is null ? HistoricalTradeSide.Sale : HistoricalTradeSide.Purchase
                : spent?.Asset == "USD" ? HistoricalTradeSide.Purchase
                : received?.Asset == "USD" ? HistoricalTradeSide.Sale
                : export && spent?.Asset == "BRL" ? HistoricalTradeSide.Purchase
                : export && received?.Asset == "BRL" ? HistoricalTradeSide.Sale : historical?.P2PSide;
            if (side is not (HistoricalTradeSide.Purchase or HistoricalTradeSide.Sale) ||
                historical?.P2PSide is { } declaredSide && declaredSide != side)
                issues |= SettlementUnproven;
            sale = side == HistoricalTradeSide.Sale;
            if (export && sale && !issues.HasFlag(SettlementUnproven) && spent is { Account: "Spot" })
            {
                var seller = ledgers[Key(spent)];
                seller.P2PSoldQuantity = seller.P2PSoldQuantity is decimal previous
                    ? InventoryArithmetic.AddExact(previous, -spent.Change) : null;
            }
        }

        bool purchase = !sale && operation is (BinanceOperation.Buy or BinanceOperation.Spend or
            BinanceOperation.Convert or BinanceOperation.FiatPurchase or BinanceOperation.P2P);
        decimal? creditBasis = null;
        (decimal? Known, decimal? Unpriced) transferred = (null, null);
        bool estimated = historical?.Principal?.Estimated == true;
        if (carry)
        {
            bool continuity = Proven(historical?.Continuity);
            if (continuity)
                item.LocalSources.Add(historical!.Continuity!);
            if (received is null || spent is null ||
                (transfer ? !continuity && item.Group.Evidence != BinanceGroupEvidence.VerifiedReference &&
                    !(export && item.Group.Evidence == BinanceGroupEvidence.CompatibleLegs)
                    : !continuity || item.Group.Evidence != BinanceGroupEvidence.VerifiedReference))
                issues |= ContinuityUnproven;
        }
        else if (earnYield || export && operation == BinanceOperation.Reward)
        {
            // A named remuneration has no new cash contributed to the wallet's invested capital.
            creditBasis = 0m;
            item.LocalSources.Add(new("Exchange remuneration without an acquisition payment"));
        }
        else if (received is not null && !issues.HasFlag(SettlementUnproven) &&
            (purchase || sale || operation is BinanceOperation.Deposit or BinanceOperation.Reward or BinanceOperation.FiatWithdrawal))
        {
            decimal? directUsd = operation is BinanceOperation.Deposit or BinanceOperation.Reward
                ? null
                : received?.Asset == "USD" ? received.Change
                : spent?.Asset == "USD" ? -spent.Change : null;
            creditBasis = HistoricalValue(historical?.Principal, directUsd,
                allowZero: operation is BinanceOperation.Deposit or BinanceOperation.Reward, item, HistoricalCostUnknown, ref issues);
        }

        var debits = new Dictionary<InventoryKey, decimal>();
        if (spent is not null && (!export || !IsCashSettlement(Key(spent))))
            debits.Add(Key(spent), -spent.Change);
        var netReceived = received?.Change ?? 0m;
        foreach (var fee in fees)
        {
            token.ThrowIfCancellationRequested();
            var leg = fee.Source.Movement!;
            var key = Key(leg);
            var quantity = -leg.Change;
            if (received is not null && key == Key(received))
            {
                var net = InventoryArithmetic.AddExact(netReceived, -quantity);
                if (net is null || net < 0m)
                {
                    Block(item, ledgers, net is null ? PrecisionLimit : NegativeInventory, token);
                    return;
                }
                netReceived = net.Value;
                continue;
            }

            if (!export || !IsCashSettlement(key))
            {
                var total = InventoryArithmetic.AddExact(debits.GetValueOrDefault(key), quantity);
                if (!total.HasValue)
                {
                    Block(item, ledgers, PrecisionLimit, token);
                    return;
                }
                debits[key] = total.Value;
            }
            if (purchase && !issues.HasFlag(SettlementUnproven))
            {
                var feeEvidence = evidence.Fees?.GetValueOrDefault(fee.Source.RecordNumber);
                estimated |= feeEvidence?.Estimated == true;
                var usd = HistoricalValue(feeEvidence,
                    leg.Asset == "USD" ? quantity : null, allowZero: false, item, FeeValueUnknown, ref issues);
                if (creditBasis is decimal basis && usd is decimal feeUsd)
                {
                    creditBasis = AddBasis(basis, feeUsd, export);
                    if (creditBasis is null)
                        issues |= PrecisionLimit;
                }
                else
                    creditBasis = null;
            }
        }

        if (carry && received is not null && spent is not null && !issues.HasFlag(ContinuityUnproven))
        {
            var origin = ledgers[Key(spent)];
            estimated |= origin.Estimated;
            if (export)
                transferred = MovedBasis(origin, -spent.Change);
            if (origin.Capital is decimal before && origin.Quantity is decimal quantity &&
                debits.TryGetValue(Key(spent), out var debit) && quantity >= debit)
            {
                var moved = Debit(origin, -spent.Change, export);
                creditBasis = moved.Capital is decimal remainder ? AddBasis(before, -remainder, export) : null;
                if (creditBasis is null)
                    issues |= PrecisionLimit;
            }
            if (creditBasis is null)
                issues |= HistoricalCostUnknown;
        }
        if (sale && received is not null && netReceived != received.Change && creditBasis is decimal gross)
        {
            creditBasis = InventoryArithmetic.Proportion(gross, netReceived, received.Change);
            if (creditBasis is null)
                issues |= PrecisionLimit;
        }

        bool debitInventoryPending = ApplyDebits(debits, ledgers, export, token);
        bool creditInventoryPending = received is not null && netReceived > 0m &&
            (!export || !IsCashSettlement(Key(received))) &&
            ApplyCredit(ledgers[Key(received)], netReceived, creditBasis, transferred, estimated,
                purchase && !issues.HasFlag(SettlementUnproven), export);

        if ((debitInventoryPending || !export && creditInventoryPending) && item.Keys.Count > 1)
            issues |= RelatedInventoryPending;
        // Missing USD valuation of a proved credit does not change a calculable debit from an existing position.
        var creditIssues = export && !carry && received is not null
            ? issues & (HistoricalCostUnknown | FeeValueUnknown) : None;
        var source = item.CreateSource(issues);
        foreach (var key in item.Keys)
        {
            token.ThrowIfCancellationRequested();
            ledgers[key].Issues |= received is not null && key == Key(received) ? issues : issues & ~creditIssues;
            ledgers[key].Sources.Add(source);
        }
    }

    private static bool ApplyDebits(Dictionary<InventoryKey, decimal> debits,
        Dictionary<InventoryKey, Ledger> ledgers, bool export, CancellationToken token)
    {
        bool pending = false;
        foreach (var (key, debit) in debits)
        {
            token.ThrowIfCancellationRequested();
            var ledger = ledgers[key];
            pending |= (ledger.Issues & ~AccountPending) != None;
            var updated = Debit(ledger, debit, export);
            if (export)
                TrackDebit(ledger, ledger.Quantity, debit);
            ledger.Quantity = updated.Quantity;
            ledger.Capital = updated.Capital;
            if (updated.Quantity == 0m)
                ledger.Estimated = false;
            ledger.Issues |= updated.Issues;
            pending |= updated.Quantity is null || updated.Capital is null;
        }
        return pending;
    }

    private static bool ApplyCredit(Ledger ledger, decimal netReceived, decimal? creditBasis,
        (decimal? Known, decimal? Unpriced) transferred, bool estimated, bool tracksPurchase, bool export)
    {
        var qty = ledger.Quantity is decimal previous ? InventoryArithmetic.AddExact(previous, netReceived) : null;
        if (!qty.HasValue && ledger.Quantity.HasValue)
            ledger.Issues |= PrecisionLimit;
        decimal? capital = null;
        if (qty.HasValue && ledger.Capital is decimal previousCapital && creditBasis is decimal incoming)
        {
            capital = AddBasis(previousCapital, incoming, export);
            if (capital is null)
                ledger.Issues |= PrecisionLimit;
        }
        ledger.Quantity = qty;
        ledger.Capital = capital;
        if (export)
            TrackCredit(ledger, creditBasis ?? transferred.Known ?? 0m,
                creditBasis is not null ? 0m : transferred.Unpriced ?? netReceived);
        ledger.Estimated |= estimated;
        if (tracksPurchase)
        {
            ledger.AcquiredQuantity = ledger.AcquiredQuantity is decimal acquired
                ? InventoryArithmetic.AddExact(acquired, netReceived) : null;
            ledger.HistoricalOutlayUsd = ledger.HistoricalOutlayUsd is decimal outlay && creditBasis is decimal paid
                ? AddBasis(outlay, paid, export) : null;
        }
        return qty is null || capital is null;
    }

    private static void ApplyEarnPrincipal(GroupWork item, WalletMovement leg, Ledger spot,
        Dictionary<InventoryKey, Ledger> earn)
    {
        var key = new InventoryKey(leg.Operation.Contains("Flexible", StringComparison.Ordinal)
            ? "Earn Flexible" : "Earn Locked", leg.Asset);
        if (!earn.TryGetValue(key, out var pool))
            earn.Add(key, pool = new Ledger(key) { Quantity = 0m, Capital = 0m, KnownCapital = 0m, Unpriced = 0m });

        var from = leg.Change < 0m ? spot : pool;
        var to = leg.Change < 0m ? pool : spot;
        decimal quantity = Math.Abs(leg.Change);
        // The export can start after an Earn subscription. Only the portion observed in the pool can carry a known basis.
        var evidencedQuantity = leg.Change > 0m && from.Quantity is decimal available ? Math.Min(available, quantity) : quantity;
        var leaving = evidencedQuantity == 0m ? (Quantity: (decimal?)0m, Capital: (decimal?)0m, Issues: None)
            : Debit(from, evidencedQuantity, export: true);
        var tracked = evidencedQuantity == 0m ? (Known: (decimal?)0m, Unpriced: (decimal?)0m)
            : MovedBasis(from, evidencedQuantity);
        if (evidencedQuantity > 0m)
            TrackDebit(from, from.Quantity, evidencedQuantity);
        decimal missing = quantity - evidencedQuantity;
        TrackCredit(to, tracked.Known ?? 0m,
            InventoryArithmetic.AddCapital(tracked.Unpriced ?? evidencedQuantity, missing) ?? quantity);
        decimal? basis = missing == 0m && from.Capital is decimal before && leaving.Capital is decimal after
            ? InventoryArithmetic.AddCapital(before, -after) : null;
        to.Quantity = to.Quantity is decimal previous ? InventoryArithmetic.AddExact(previous, quantity) : null;
        to.Capital = to.Capital is decimal saved && basis is decimal moved
            ? InventoryArithmetic.AddCapital(saved, moved) : null;
        to.Estimated |= from.Estimated;
        from.Quantity = leaving.Quantity;
        from.Capital = leaving.Capital;
        if (from.Quantity == 0m)
            from.Estimated = false;
        spot.Issues |= leaving.Issues;
        if (spot.Capital is null)
            spot.Issues |= HistoricalCostUnknown;
        spot.Sources.Add(item.CreateSource(leaving.Issues | (basis is null ? HistoricalCostUnknown : None)));
    }

    private static (decimal? Known, decimal? Unpriced) MovedBasis(Ledger ledger, decimal amount)
    {
        if (ledger.Quantity is not decimal quantity || quantity <= 0m || amount > quantity)
            return (null, null);
        return (ledger.KnownCapital is decimal known ? InventoryArithmetic.Proportion(known, amount, quantity) : null,
            ledger.Unpriced is decimal unknown ? InventoryArithmetic.Proportion(unknown, amount, quantity) : null);
    }

    private static void TrackDebit(Ledger ledger, decimal? before, decimal amount)
    {
        if (before is not decimal quantity || quantity <= 0m || amount > quantity)
        {
            ledger.KnownCapital = null;
            ledger.Unpriced = null;
            return;
        }
        if (before == amount)
        {
            ledger.KnownCapital = 0m;
            ledger.Unpriced = 0m;
            return;
        }
        ledger.KnownCapital = ledger.KnownCapital is decimal known
            ? InventoryArithmetic.Proportion(known, quantity - amount, quantity) : null;
        ledger.Unpriced = ledger.Unpriced is decimal unknown
            ? InventoryArithmetic.Proportion(unknown, quantity - amount, quantity) : null;
    }

    private static void TrackCredit(Ledger ledger, decimal basis, decimal unpriced)
    {
        ledger.KnownCapital = ledger.KnownCapital is decimal known ? InventoryArithmetic.AddCapital(known, basis) : null;
        ledger.Unpriced = ledger.Unpriced is decimal quantity ? InventoryArithmetic.AddCapital(quantity, unpriced) : null;
    }

    private static decimal? HistoricalValue(HistoricUsdAmount? evidence, decimal? directUsd, bool allowZero,
        GroupWork item, ReconstructionIssue unknown, ref ReconstructionIssue issues)
    {
        if (evidence is not null)
        {
            if (Proven(evidence.Source))
                item.LocalSources.Add(evidence.Source);
            if (!Proven(evidence.Source) || evidence.Amount < 0m || evidence.Amount == 0m && !allowZero ||
                directUsd.HasValue && directUsd.Value != evidence.Amount)
            {
                issues |= InvalidEvidence | unknown;
                return null;
            }
            return evidence.Amount;
        }
        if (directUsd is null)
            issues |= unknown;
        return directUsd;
    }

    private static decimal? AddBasis(decimal left, decimal right, bool export) =>
        export ? InventoryArithmetic.AddCapital(left, right) : InventoryArithmetic.AddExact(left, right);

    private static (decimal? Quantity, decimal? Capital, ReconstructionIssue Issues) Debit(Ledger ledger, decimal amount, bool export)
    {
        if (ledger.Quantity is not decimal before)
            return (null, null, None);
        if (amount > before)
            return (null, null, NegativeInventory);
        var remaining = InventoryArithmetic.AddExact(before, -amount);
        if (remaining is null)
            return (null, null, PrecisionLimit);
        if (remaining.Value == 0m)
            return (0m, 0m, None);
        if (ledger.Capital is not decimal capital)
            return (remaining, null, None);
        var basis = InventoryArithmetic.RemainingCapital(capital, before, remaining.Value, roundCapital: export);
        return (remaining, basis, basis is null ? PrecisionLimit : None);
    }
}
