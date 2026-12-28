using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;

namespace CryptoInvestmentManagement.Domain.History;

public enum HistoryCoverage { Empty, Unavailable, Partial, Complete, TotalUnavailable }
public enum HistoryQuoteState { Unavailable, Fresh, Cached, Stale, Ambiguous }

public sealed record HistorySummary(DateOnly ReferenceDate, DateTimeOffset EvaluatedAtUtc, int LocalOffsetMinutes,
    decimal? InvestedUsd, decimal? ValueUsd, decimal? ProfitUsd, decimal? ReturnPercentage, decimal? ValuedSubtotalUsd,
    int PositionCount, int ValuedPositionCount, HistoryCoverage Coverage, bool UsesStaleQuotes)
{
    public DateOnly Id => ReferenceDate;
}

public sealed record HistoricalPosition(int PositionId, string Symbol, string? MarketPair, decimal Quantity,
    decimal? InvestedUsd, decimal? AveragePriceUsd, decimal? QuoteUsd, decimal? ValueUsd, decimal? ProfitUsd,
    decimal? ReturnPercentage, HistoryQuoteState QuoteState, DateTimeOffset? QuoteAtUtc, bool IsAmbiguous)
{
    public string? ManualQuoteSource { get; init; }
    public string? Source => QuoteUsd.HasValue ? ManualQuoteSource is not null ? "Manual" : "Binance" : null;
}

public sealed record HistorySnapshot(HistorySummary Summary, IReadOnlyList<HistoricalPosition> Positions);
public sealed record PositionHistoryPoint(DateOnly Date, DateTimeOffset EvaluatedAtUtc, HistoricalPosition Position);

public sealed record AssetHistoryPoint(DateOnly Date, DateTimeOffset EvaluatedAtUtc, string? MarketPair,
    decimal? Quantity, decimal? InvestedUsd, decimal? ValueUsd, decimal? ProfitUsd, decimal? ReturnPercentage,
    HistoryCoverage Coverage, bool UsesStaleQuotes);

public static class HistoryEvaluation
{
    public static HistoryCoverage Coverage(PortfolioSummary summary) =>
        Coverage(summary.Positions.Count, summary.ValuedPositionCount, summary.CurrentValue);

    public static HistoryCoverage Coverage(int count, int valued, decimal? value) => count == 0 ? HistoryCoverage.Empty
        : valued == 0 ? HistoryCoverage.Unavailable
        : valued < count ? HistoryCoverage.Partial
        : value.HasValue ? HistoryCoverage.Complete : HistoryCoverage.TotalUnavailable;

    public static AssetHistoryPoint? ForAsset(HistorySnapshot snapshot, string symbol)
    {
        var key = MarketPrice.NormalizeSymbol(symbol) ?? throw new ArgumentException("Enter a valid asset symbol.", nameof(symbol));
        var rows = snapshot.Positions.Where(row => MarketPrice.NormalizeSymbol(row.Symbol) == key).ToArray();
        return ForResolvedRows(snapshot.Summary.ReferenceDate, snapshot.Summary.EvaluatedAtUtc, rows);
    }

    public static AssetHistoryPoint? ForResolvedRows(DateOnly date, DateTimeOffset evaluatedAtUtc,
        IReadOnlyCollection<HistoricalPosition> rows)
    {
        var pairs = rows.Select(row => row.MarketPair).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (rows.Count == 0 || pairs.Length > 1 || rows.Any(row => row.IsAmbiguous))
            return null;

        var summary = PortfolioCalculator.Consolidate(rows.Select(row =>
            new PositionValuation(row.PositionId, row.Symbol, row.Quantity, row.InvestedUsd, 0m,
                row.AveragePriceUsd, row.QuoteUsd, row.ValueUsd, row.ProfitUsd, row.ReturnPercentage)));
        return new AssetHistoryPoint(date, evaluatedAtUtc, pairs.SingleOrDefault(),
            FinancialArithmetic.Sum(rows.Select(row => row.Quantity)), summary.TotalInvested, summary.CurrentValue,
            summary.TotalProfit, summary.ReturnPercentage, Coverage(summary),
            rows.Any(row => row.ValueUsd.HasValue && row.QuoteState == HistoryQuoteState.Stale));
    }
}
