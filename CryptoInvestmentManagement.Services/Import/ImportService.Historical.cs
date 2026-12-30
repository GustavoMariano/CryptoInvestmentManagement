using System.Globalization;
using System.Text.RegularExpressions;
using CryptoInvestmentManagement.Domain.Import;
using CryptoInvestmentManagement.Services.MarketData;

namespace CryptoInvestmentManagement.Services.Import;

public sealed partial class ImportService
{
    private static TimeZoneInfo? ExportClock(string file)
    {
        var match = Regex.Match(Path.GetFileName(file),
            @"^Binance-Transaction-History-\d{12}\(UTC-(?<sign>[+-])(?<hour>\d{1,2})(?::(?<minute>\d{2}))?\)(?:-part\d+-of\d+)?\.csv$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        if (!match.Success)
            return null;
        int hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        int minute = match.Groups["minute"].Success ? int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture) : 0;
        if (minute >= 60 || hour > 14 || hour == 14 && minute != 0)
            return null;
        var offset = TimeSpan.FromMinutes((match.Groups["sign"].Value == "-" ? -1 : 1) * (hour * 60 + minute));
        return TimeZoneInfo.CreateCustomTimeZone("Binance export", offset, "Binance export", "Binance export");
    }

    private static async Task<PositionReconstructionEvidence> ReadExportEvidenceAsync(BinanceGroupingResult grouping,
        MarketQuoteService market, CancellationToken token)
    {
        var principal = new Dictionary<int, HistoricalOperationEvidence>();
        var fees = new Dictionary<int, HistoricUsdAmount>();
        var rates = market.BeginHistoricalLookup();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, budget.Token);

        async Task<HistoricUsdAmount?> ValueAsync(ClassifiedBinanceMovement leg)
        {
            var movement = leg.Source.Movement!;
            var time = leg.Source.UsesExportClock ? null : (DateTimeOffset?)movement.OccurredAt;
            (decimal Rate, string Source)? rate;
            if (budget.IsCancellationRequested)
                rates.StopRequests();
            try { rate = await rates.InUsdAsync(movement.Asset, time, linked.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (budget.IsCancellationRequested && !token.IsCancellationRequested)
            {
                rates.StopRequests();
                rate = await rates.InUsdAsync(movement.Asset, time, token).ConfigureAwait(false);
            }
            return rate is { } value && InventoryArithmetic.Value(Math.Abs(movement.Change), value.Rate) is decimal usd
                ? new(usd, new LocalImportEvidence(value.Source), Estimated: movement.Asset != "USD") : null;
        }

        foreach (var group in grouping.Groups.OrderBy(g => g.Records[0].Source.Movement?.OccurredAt))
        {
            token.ThrowIfCancellationRequested();
            if (group.Status is BinanceGroupStatus.Ambiguous or BinanceGroupStatus.OutOfScope ||
                (group.Issues & ~(BinanceGroupIssue.OperationPending | BinanceGroupIssue.ReferenceRequired |
                    BinanceGroupIssue.MissingLeg)) != 0)
                continue;
            if (group.Records.Any(row => row.Source.Movement?.Account != "Spot"))
                continue;

            var legs = group.Records.Where(row => row.Operation != BinanceOperation.Fee).ToArray();
            var credit = legs.FirstOrDefault(row => row.Source.Movement?.Change > 0m);
            var debit = legs.FirstOrDefault(row => row.Source.Movement?.Change < 0m);
            var operation = legs.FirstOrDefault()?.Operation;
            if (credit is null || operation is not (BinanceOperation.Buy or BinanceOperation.Spend or
                    BinanceOperation.Convert or BinanceOperation.FiatPurchase or BinanceOperation.P2P or
                    BinanceOperation.Revenue or BinanceOperation.Sold))
                continue;

            var credited = credit.Source.Movement!;
            bool standaloneAcquisition = legs.Length == 1 && !BinanceOperationClassifier.IsFiatSettlementAsset(credited.Asset) &&
                operation is BinanceOperation.Buy or BinanceOperation.P2P or BinanceOperation.FiatPurchase or
                    BinanceOperation.Convert or BinanceOperation.Revenue;
            if (debit is null && !standaloneAcquisition)
                continue;
            if (operation is BinanceOperation.Sold or BinanceOperation.Revenue &&
                BinanceOperationClassifier.IsFiatSettlementAsset(credited.Asset))
                continue;
            bool explicitUsd = debit?.Source.Movement?.Asset == "USD" || credited.Asset == "USD";
            if (!explicitUsd)
            {
                var baseLeg = operation is BinanceOperation.Sold or BinanceOperation.Revenue ? credit : debit ?? credit;
                var value = await ValueAsync(baseLeg).ConfigureAwait(false);
                if (value is null && debit is not null && baseLeg != credit &&
                    !BinanceOperationClassifier.IsFiatSettlementAsset(credited.Asset))
                    value = await ValueAsync(credit).ConfigureAwait(false);
                if (value is not null)
                    principal[group.Records[0].Source.RecordNumber] = new(value);
            }
            foreach (var fee in group.Records.Where(row => row.Operation == BinanceOperation.Fee &&
                row.Source.Movement?.Asset != credited.Asset && row.Source.Movement?.Asset != "USD"))
            {
                if (await ValueAsync(fee).ConfigureAwait(false) is { } value)
                    fees[fee.Source.RecordNumber] = value;
            }
        }
        return new(CsvEvidence.Coverages, principal, fees);
    }
}
