using System.Runtime.CompilerServices;
using CryptoInvestmentManagement.Domain.History;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;
using Microsoft.Data.Sqlite;

namespace CryptoInvestmentManagement.Services.History;

public sealed record HistoryRecordingResult(HistoryWriteState State, Exception? Cause = null);

public sealed class PortfolioHistoryService(HistoryStore store, LocalSettingsStore settings,
    TimeProvider? clock = null, LocalDiagnosticLog? diagnostics = null)
{
    private static readonly ConditionalWeakTable<TimeProvider, EvaluationOrder> Orders = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly EvaluationOrder _order = Orders.GetValue(clock ?? TimeProvider.System, static _ => new EvaluationOrder());

    public IReadOnlyList<HistorySummary> GetSeries(DateOnly? from = null, DateOnly? through = null) =>
        store.GetSummaries(from, through);

    public HistorySummary? GetLatest() => store.GetLatest();
    public HistorySnapshot? GetDetails(DateOnly id) => store.GetDetails(id);

    public IReadOnlyList<PositionHistoryPoint> GetPositionSeries(int positionId, DateOnly? from = null, DateOnly? through = null) =>
        store.GetPositionSeries(positionId, from, through);

    public IReadOnlyList<AssetHistoryPoint> GetAssetSeries(string symbol, DateOnly? from = null, DateOnly? through = null) =>
        store.GetAssetSeries(symbol, from, through);

    public int Clear(bool authorized) => store.Clear(authorized);

    internal long BeginEvaluation()
    {
        var started = _clock.GetUtcNow().UtcTicks;
        long previous;
        long order;
        do
        {
            previous = Interlocked.Read(ref _order.LastStart);
            order = Math.Max(started, previous + 1);
        } while (Interlocked.CompareExchange(ref _order.LastStart, order, previous) != previous);
        return order;
    }

    internal HistoryRecordingResult Record(PortfolioSnapshot portfolio, long startOrder, CancellationToken cancellation)
    {
        var evaluated = _clock.GetUtcNow();
        if (!settings.Load().Settings.PortfolioHistoryEnabled)
            return new HistoryRecordingResult(HistoryWriteState.Disabled);

        var local = TimeZoneInfo.ConvertTime(evaluated, _clock.LocalTimeZone);
        var summary = portfolio.Summary;
        var positions = summary.Positions.Select(position =>
        {
            var quote = portfolio.Market.ForSymbol(position.Symbol);
            var price = position.UnitPriceUsd.HasValue ? quote.PriceUsd : null;
            var ambiguous = quote.Error == MarketError.Ambiguous;
            var state = price is null ? (ambiguous ? HistoryQuoteState.Ambiguous : HistoryQuoteState.Unavailable)
                : quote.Availability switch
                {
                    QuoteAvailability.Fresh => HistoryQuoteState.Fresh,
                    QuoteAvailability.Stale => HistoryQuoteState.Stale,
                    _ => HistoryQuoteState.Cached
                };
            return new HistoricalPosition(position.Id, position.Symbol!, price.HasValue ? quote.Price?.Pair : null,
                position.Quantity, position.AmountInvested, position.AveragePurchaseValue, price, position.CurrentValue,
                position.UnrealizedProfit, position.ReturnPercentage, state, price.HasValue ? quote.QuotedAtUtc : null, ambiguous)
            { ManualQuoteSource = price.HasValue ? quote.ManualQuote?.Source : null };
        }).ToArray();
        var capture = new HistorySnapshot(new HistorySummary(DateOnly.FromDateTime(local.DateTime), evaluated, (int)local.Offset.TotalMinutes,
            summary.TotalInvested, summary.CurrentValue, summary.TotalProfit, summary.ReturnPercentage, summary.ValuedSubtotal,
            summary.Positions.Count, summary.ValuedPositionCount, HistoryEvaluation.Coverage(summary),
            positions.Any(position => position.ValueUsd.HasValue && position.QuoteState == HistoryQuoteState.Stale)),
            Array.AsReadOnly(positions));

        try
        {
            cancellation.ThrowIfCancellationRequested();
            return settings.WhileHistoryEnabled(
                () => new HistoryRecordingResult(store.Record(capture, startOrder, cancellation, portfolio.Revision)),
                new HistoryRecordingResult(HistoryWriteState.Disabled));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            diagnostics?.TryWrite(DiagnosticEvent.HistoryWrite, error);
            return new HistoryRecordingResult(HistoryWriteState.Failed, error);
        }
    }

    private sealed class EvaluationOrder
    {
        public long LastStart;
    }
}
