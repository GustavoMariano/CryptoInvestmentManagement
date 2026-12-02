using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.History;
using CryptoInvestmentManagement.Services.History;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal enum HistoryPeriod { Days7, Days30, Days90, Year, All, Custom }
internal enum HistoryScope { Portfolio, Asset, Position }
internal enum HistoryMetric { Invested, Value, Profit, Return }

internal sealed record HistoryPoint(DateOnly Date, decimal? Invested, decimal? Value, decimal? Profit, decimal? Return,
    HistoryCoverage Coverage, bool Stale)
{
    public decimal? For(HistoryMetric metric) => metric switch
    {
        HistoryMetric.Invested => Invested,
        HistoryMetric.Value => Value,
        HistoryMetric.Profit => Profit,
        _ => Return
    };
}

internal sealed record HistoryQuery(HistoryScope Scope, string Reference, DateOnly? From, DateOnly? Through)
{
    public string? Error => (From > Through, Scope) switch
    {
        (true, _) => "HistoryBadRange",
        (_, HistoryScope.Asset) when MarketPrice.NormalizeSymbol(Reference) is null => "GoalInvalidAsset",
        (_, HistoryScope.Position) when !int.TryParse(Reference, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0
            => "HistoryBadPosition",
        _ => null
    };

    public IReadOnlyList<HistoryPoint> Read(PortfolioHistoryService history) => Scope switch
    {
        HistoryScope.Asset => history.GetAssetSeries(Reference, From, Through).Select(row =>
            new HistoryPoint(row.Date, row.InvestedUsd, row.ValueUsd, row.ProfitUsd, row.ReturnPercentage,
                row.Coverage, row.UsesStaleQuotes)).ToArray(),
        HistoryScope.Position => history.GetPositionSeries(int.Parse(Reference, CultureInfo.InvariantCulture), From, Through)
            .Select(row => new HistoryPoint(row.Date, row.Position.InvestedUsd, row.Position.ValueUsd,
                row.Position.ProfitUsd, row.Position.ReturnPercentage,
                row.Position.ValueUsd.HasValue ? HistoryCoverage.Complete : HistoryCoverage.Unavailable,
                row.Position.QuoteState == HistoryQuoteState.Stale)).ToArray(),
        _ => history.GetSeries(From, Through).Select(row =>
            new HistoryPoint(row.ReferenceDate, row.InvestedUsd, row.ValueUsd, row.ProfitUsd, row.ReturnPercentage,
                row.Coverage, row.UsesStaleQuotes)).ToArray()
    };

    public static HistoryQuery For(HistoryScope scope, string reference, HistoryPeriod period, DateOnly today, DateOnly start, DateOnly end) =>
        new(scope, reference.Trim(), period switch
        {
            HistoryPeriod.Days7 => today.AddDays(-6), HistoryPeriod.Days30 => today.AddDays(-29),
            HistoryPeriod.Days90 => today.AddDays(-89), HistoryPeriod.Year => today.AddYears(-1).AddDays(1),
            HistoryPeriod.Custom => start, _ => null
        }, period == HistoryPeriod.All ? null : period == HistoryPeriod.Custom ? end : today);

    public static IReadOnlyList<IReadOnlyList<HistoryPoint>> Runs(IReadOnlyList<HistoryPoint> points, HistoryMetric metric)
    {
        var result = new List<IReadOnlyList<HistoryPoint>>();
        List<HistoryPoint>? run = null;
        foreach (var point in points)
        {
            if (!point.For(metric).HasValue)
            {
                run = null;
                continue;
            }
            if (run is null || point.Date.DayNumber - run[^1].Date.DayNumber != 1)
            {
                run = [];
                result.Add(run);
            }
            run.Add(point);
        }
        return result;
    }
}
