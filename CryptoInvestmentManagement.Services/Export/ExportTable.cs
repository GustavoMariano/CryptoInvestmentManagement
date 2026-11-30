using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Services.Export;

internal enum ColumnKind { Text, Number, Usd, Percent, Date }

internal sealed record ExportColumn(string Header, ColumnKind Kind, double Width);

internal static class ExportTable
{
    internal static readonly ExportColumn[] PositionColumns =
    [
        new("Symbol", ColumnKind.Text, 18),
        new("Quantity", ColumnKind.Number, 33),
        new("Average price (USD)", ColumnKind.Usd, 34),
        new("Quote (USD)", ColumnKind.Usd, 34),
        new("Invested (USD)", ColumnKind.Usd, 34),
        new("Current value (USD)", ColumnKind.Usd, 34),
        new("Profit or loss (USD)", ColumnKind.Usd, 34),
        new("Return (%)", ColumnKind.Percent, 34),
        new("Invested share (%)", ColumnKind.Percent, 34),
        new("Asset share (%)", ColumnKind.Percent, 34),
        new("Legacy target (USD)", ColumnKind.Usd, 34),
        new("Quote state", ColumnKind.Text, 27),
        new("Quote retrieved (UTC)", ColumnKind.Date, 29),
        new("Source", ColumnKind.Text, 14)
    ];

    internal static IEnumerable<object?[]> Positions(PortfolioSnapshot snapshot)
    {
        foreach (var position in snapshot.Summary.Positions)
        {
            var quote = snapshot.Market.ForSymbol(position.Symbol);
            yield return
            [
                position.Symbol, position.Quantity, position.AveragePurchaseValue, position.UnitPriceUsd,
                position.AmountInvested, position.CurrentValue, position.UnrealizedProfit, position.ReturnPercentage,
                position.InvestedWeightPercentage, position.AssetWeightPercentage, position.TargetProfitPrice,
                quote.DisplayState, quote.Price?.RetrievedAtUtc, quote.Price is not null ? "Binance" : null
            ];
        }
    }

    internal static string ValuationState(PortfolioSnapshot snapshot)
    {
        var summary = snapshot.Summary;
        if (summary.Positions.Count == 0)
            return "Empty";
        if (summary.ValuedPositionCount == 0)
            return "Unavailable";

        var state = summary.ValuedPositionCount < summary.Positions.Count ? "Partial"
            : summary.CurrentValue is null ? "Total unavailable" : "Complete";
        return snapshot.HasStalePrices ? $"{state} (includes stale quotes)" : state;
    }
}
