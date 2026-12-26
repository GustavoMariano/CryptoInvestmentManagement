using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Domain.Simulations;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.Services.History;
using CryptoInvestmentManagement.Services.MarketData;

namespace CryptoInvestmentManagement.Services.Portfolio;

public sealed class PortfolioSnapshot
{
    internal PortfolioSnapshot(IReadOnlyList<Coin> positions, MarketSnapshot market, WalletRevision revision)
        : this(positions, PortfolioCalculator.Calculate(positions.Select(position =>
            (position, market.ForSymbol(position.Symbol).Price?.Price))), market, revision)
    {
    }

    internal PortfolioSnapshot(IReadOnlyList<Coin> positions, PortfolioSummary summary, MarketSnapshot market,
        WalletRevision revision, HistoryRecordingResult? historyRecording = null)
    {
        Positions = positions;
        Summary = summary;
        Market = market;
        Revision = revision;
        HistoryRecording = historyRecording;
    }

    internal IReadOnlyList<Coin> Positions { get; }
    internal WalletRevision Revision { get; }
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
    public bool IsCurrent(PortfolioSnapshot snapshot) => coins.IsCurrent(snapshot.Revision);

    public PortfolioSnapshot Load() => Load(recordHistory: true);

    public PortfolioSnapshot Load(bool recordHistory)
    {
        var start = recordHistory ? history?.BeginEvaluation() : null;
        var (positions, revision) = coins.ReadPositions();
        var snapshot = new PortfolioSnapshot(positions.AsReadOnly(),
            market.ReadCached(positions.Select(position => position.Symbol)), revision);
        var recorded = Record(snapshot, start);
        EnsureCurrent(recorded);
        return recorded;
    }

    public async Task<PortfolioSnapshot> RefreshAsync(PortfolioSnapshot snapshot, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        EnsureCurrent(snapshot);
        var start = history?.BeginEvaluation();
        var quotes = await market.RefreshAsync(snapshot.Symbols, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var updated = new PortfolioSnapshot(snapshot.Positions, quotes, snapshot.Revision);
        var result = quotes.UpdateState == MarketUpdateState.Busy ? updated : Record(updated, start, cancellation);
        EnsureCurrent(result);
        return result;
    }

    public PortfolioSnapshot Reassess(PortfolioSnapshot snapshot)
    {
        EnsureCurrent(snapshot);
        var quotes = market.Reassess(snapshot.Market);
        return ReferenceEquals(snapshot.Market, quotes) ? snapshot
            : new PortfolioSnapshot(snapshot.Positions, snapshot.Summary, quotes, snapshot.Revision, snapshot.HistoryRecording);
    }

    private PortfolioSnapshot Record(PortfolioSnapshot snapshot, long? start, CancellationToken cancellation = default) =>
        history is not null && start is long order
            ? new PortfolioSnapshot(snapshot.Positions, snapshot.Summary, snapshot.Market, snapshot.Revision,
                history.Record(snapshot, order, cancellation))
            : snapshot;

    private void EnsureCurrent(PortfolioSnapshot snapshot)
    {
        if (!IsCurrent(snapshot))
            throw new PortfolioSnapshotOutdatedException();
    }
}

public sealed class PortfolioSnapshotOutdatedException()
    : InvalidOperationException("The wallet changed after this portfolio assessment. Load it again.");
