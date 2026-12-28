using CryptoInvestmentManagement.Domain.Import;
using static CryptoInvestmentManagement.Services.Import.ReconstructionIssue;

namespace CryptoInvestmentManagement.Services.Import;

public sealed partial class PositionReconstructor
{
    private static void Apply(GroupWork item, PositionReconstructionEvidence evidence,
        Dictionary<InventoryKey, Ledger> ledgers, bool export, CancellationToken token)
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
        if ((accountPending && !transfer) || operation is BinanceOperation.EarnPrincipal or BinanceOperation.EarnYield)
        {
            Block(item, ledgers, AccountPending, token);
            return;
        }
        if (operation is BinanceOperation.Unknown or BinanceOperation.InvalidRecord or BinanceOperation.Fee or BinanceOperation.Futures)
        {
            Block(item, ledgers, UnsupportedOperation, token);
            return;
        }
        if (operation == BinanceOperation.AssetRecovery)
        {
            Block(item, ledgers, HistoricalCostUnknown, token);
            return;
        }

        var issues = accountPending ? AccountPending : None;
        bool sale = operation is BinanceOperation.Sold or BinanceOperation.Revenue;
        bool external = false;
        if (operation is (BinanceOperation.P2P or BinanceOperation.FiatPurchase) && (received is null || spent is null))
        {
            if (!Proven(historical?.ExternalSettlement) || operation == BinanceOperation.FiatPurchase && received is null)
                issues |= SettlementUnproven;
            else
                item.LocalSources.Add(historical!.ExternalSettlement!);
            external = true;
        }
        if (operation == BinanceOperation.P2P)
        {
            var side = external ? received is null ? HistoricalTradeSide.Sale : HistoricalTradeSide.Purchase
                : spent?.Asset == "USD" ? HistoricalTradeSide.Purchase
                : received?.Asset == "USD" ? HistoricalTradeSide.Sale : historical?.P2PSide;
            if (side is not (HistoricalTradeSide.Purchase or HistoricalTradeSide.Sale) ||
                historical?.P2PSide is { } declaredSide && declaredSide != side)
                issues |= SettlementUnproven;
            sale = side == HistoricalTradeSide.Sale;
        }

        bool purchase = !sale && operation is (BinanceOperation.Buy or BinanceOperation.Spend or
            BinanceOperation.Convert or BinanceOperation.FiatPurchase or BinanceOperation.P2P);
        decimal? creditBasis = null;
        if (carry)
        {
            bool continuity = Proven(historical?.Continuity);
            if (continuity)
                item.LocalSources.Add(historical!.Continuity!);
            if (received is null || spent is null ||
                (transfer ? !continuity && item.Group.Evidence != BinanceGroupEvidence.VerifiedReference
                    : !continuity || item.Group.Evidence != BinanceGroupEvidence.VerifiedReference))
                issues |= ContinuityUnproven;
        }
        else if (!issues.HasFlag(SettlementUnproven) &&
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
                var usd = HistoricalValue(evidence.Fees?.GetValueOrDefault(fee.Source.RecordNumber),
                    leg.Asset == "USD" ? quantity : null, allowZero: false, item, FeeValueUnknown, ref issues);
                if (creditBasis is decimal basis && usd is decimal feeUsd)
                {
                    creditBasis = InventoryArithmetic.AddExact(basis, feeUsd);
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
            if (origin.Capital is decimal before && origin.Quantity is decimal quantity && quantity >= debits[Key(spent)])
            {
                var moved = Debit(origin, -spent.Change);
                creditBasis = moved.Capital is decimal remainder ? InventoryArithmetic.AddExact(before, -remainder) : null;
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

        bool debitInventoryPending = false;
        foreach (var (key, debit) in debits)
        {
            token.ThrowIfCancellationRequested();
            var ledger = ledgers[key];
            debitInventoryPending |= (ledger.Issues & ~AccountPending) != None;
            var updated = Debit(ledger, debit);
            ledger.Quantity = updated.Quantity;
            ledger.Capital = updated.Capital;
            ledger.Issues |= updated.Issues;
            debitInventoryPending |= updated.Quantity is null || updated.Capital is null;
        }
        bool creditInventoryPending = false;
        if (received is not null && netReceived > 0m && (!export || !IsCashSettlement(Key(received))))
        {
            var ledger = ledgers[Key(received)];
            var qty = ledger.Quantity is decimal previous ? InventoryArithmetic.AddExact(previous, netReceived) : null;
            if (!qty.HasValue && ledger.Quantity.HasValue)
                ledger.Issues |= PrecisionLimit;
            decimal? capital = null;
            if (qty.HasValue && ledger.Capital is decimal previousCapital && creditBasis is decimal incoming)
            {
                capital = InventoryArithmetic.AddExact(previousCapital, incoming);
                if (capital is null)
                    ledger.Issues |= PrecisionLimit;
            }
            ledger.Quantity = qty;
            ledger.Capital = capital;
            creditInventoryPending = qty is null || capital is null;
        }

        if ((debitInventoryPending || !export && creditInventoryPending) && item.Keys.Count > 1)
            issues |= RelatedInventoryPending;
        // Missing USD valuation of a proved credit does not change a calculable debit from an existing position.
        var creditIssues = export && !carry && received is not null
            ? issues & (HistoricalCostUnknown | FeeValueUnknown) : None;
        var source = item.CreateSource();
        foreach (var key in item.Keys)
        {
            token.ThrowIfCancellationRequested();
            ledgers[key].Issues |= received is not null && key == Key(received) ? issues : issues & ~creditIssues;
            ledgers[key].Sources.Add(source);
        }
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

    private static (decimal? Quantity, decimal? Capital, ReconstructionIssue Issues) Debit(Ledger ledger, decimal amount)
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
        var basis = InventoryArithmetic.RemainingCapital(capital, before, remaining.Value);
        return (remaining, basis, basis is null ? PrecisionLimit : None);
    }
}
