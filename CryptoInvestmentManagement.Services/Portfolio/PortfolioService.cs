using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Domain.Simulations;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.Services.History;
using CryptoInvestmentManagement.Services.MarketData;

namespace CryptoInvestmentManagement.Services.Portfolio;

public sealed class PortfolioSnapshot
{
    internal PortfolioSnapshot(IReadOnlyList<Coin> positions, MarketSnapshot market)
        : this(positions, PortfolioCalculator.Calculate(positions.Select(position =>
            (position, market.ForSymbol(position.Symbol).Price?.Price))), market)
    {
    }

    internal PortfolioSnapshot(IReadOnlyList<Coin> positions, PortfolioSummary summary, MarketSnapshot market,
        HistoryRecordingResult? historyRecording = null)
    {
        Positions = positions;
        Summary = summary;
        Market = market;
        HistoryRecording = historyRecording;
    }

    internal IReadOnlyList<Coin> Positions { get; }
    internal IEnumerable<string?> Symbols => Positions.Select(position => position.Symbol);

    public PortfolioSummary Summary { get; }
    public MarketSnapshot Market { get; }
    public HistoryRecordingResult? HistoryRecording { get; }
    public bool HasStalePrices => Summary.Positions.Any(position =>
        Market.ForSymbol(position.Symbol).Availability == QuoteAvailability.Stale);

    public IReadOnlyList<PortfolioSimulationPosition> GetSimulationPositions() =>
        Array.AsReadOnly(Summary.Positions.Select(position =>
        {
            var quote = Market.ForSymbol(position.Symbol);
            var resolvedAsset = quote.Error != MarketError.Ambiguous ? quote.Price?.Pair : null;
            return new PortfolioSimulationPosition(position.Id, position.Symbol,
                new PositionAmounts(position.Quantity, position.AmountInvested), position.UnitPriceUsd, resolvedAsset);
        }).ToArray());
}

public sealed class PortfolioService(CoinAppService coins, MarketQuoteService market, PortfolioHistoryService? history = null)
{
    public PortfolioSnapshot Load()
    {
        var start = history?.BeginEvaluation();
        var positions = coins.GetAllCoins().AsReadOnly();
        var snapshot = new PortfolioSnapshot(positions, market.ReadCached(positions.Select(position => position.Symbol)));
        return Record(snapshot, start);
    }

    public async Task<PortfolioSnapshot> RefreshAsync(PortfolioSnapshot snapshot, CancellationToken cancellation = default)
    {
        var start = history?.BeginEvaluation();
        var quotes = await market.RefreshAsync(snapshot.Symbols, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var updated = new PortfolioSnapshot(snapshot.Positions, quotes);
        return quotes.UpdateState == MarketUpdateState.Busy ? updated : Record(updated, start, cancellation);
    }

    public PortfolioSnapshot Reassess(PortfolioSnapshot snapshot)
    {
        var quotes = market.Reassess(snapshot.Market);
        return ReferenceEquals(snapshot.Market, quotes) ? snapshot
            : new PortfolioSnapshot(snapshot.Positions, snapshot.Summary, quotes, snapshot.HistoryRecording);
    }

    private PortfolioSnapshot Record(PortfolioSnapshot snapshot, long? start, CancellationToken cancellation = default) =>
        history is not null && start is long order
            ? new PortfolioSnapshot(snapshot.Positions, snapshot.Summary, snapshot.Market, history.Record(snapshot, order, cancellation))
            : snapshot;
}
