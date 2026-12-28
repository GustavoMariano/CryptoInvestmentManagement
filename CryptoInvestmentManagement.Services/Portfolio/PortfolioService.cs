using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Domain.Simulations;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.Services.History;
using CryptoInvestmentManagement.Services.MarketData;
using System.Collections.Immutable;
using System.Collections.ObjectModel;

namespace CryptoInvestmentManagement.Services.Portfolio;

public sealed class PortfolioSnapshot
{
    internal PortfolioSnapshot(IReadOnlyList<Coin> positions, MarketSnapshot market, WalletRevision revision)
        : this(positions, PortfolioCalculator.Calculate(positions.Select(position =>
            (position, market.ForSymbol(position.Symbol).PriceUsd))), market, revision)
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
    internal IEnumerable<string?> Symbols => Positions.Select(position => position.Symbol)
        .Where(symbol => Market.ForSymbol(symbol).Availability != QuoteAvailability.Manual);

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
        var (positions, revision, settings) = coins.ReadPortfolioState();
        var manual = settings.Where(item => item is { Mode: AssetQuoteMode.ManualOnly, ManualQuote: not null }).ToDictionary(
            item => item.Symbol, item => new QuoteStatus(null, QuoteAvailability.Manual) { ManualQuote = item.ManualQuote },
            StringComparer.Ordinal);
        var candidates = positions.Select(position => MarketPrice.NormalizeSymbol(position.Symbol))
            .Where(symbol => symbol is not null && !manual.ContainsKey(symbol)).ToArray();
        var api = market.ReadCached(candidates);
        IncludeUnsupported(candidates, manual);
        var snapshot = new PortfolioSnapshot(positions, IncludeManual(api, manual), revision);
        var recorded = Record(snapshot, start);
        EnsureCurrent(recorded);
        return recorded;
    }

    public async Task<PortfolioSnapshot> RefreshAsync(PortfolioSnapshot snapshot, CancellationToken cancellation = default,
        bool recordHistory = true)
    {
        cancellation.ThrowIfCancellationRequested();
        EnsureCurrent(snapshot);
        var start = recordHistory ? history?.BeginEvaluation() : null;
        var quotes = await market.RefreshAsync(snapshot.Symbols, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var manual = snapshot.Market.ManualOnlySymbols.Where(key =>
            snapshot.Market.ForSymbol(key).Availability == QuoteAvailability.Manual)
            .ToDictionary(key => key, snapshot.Market.ForSymbol, StringComparer.Ordinal);
        IncludeUnsupported(snapshot.Symbols, manual);
        var updated = new PortfolioSnapshot(snapshot.Positions, IncludeManual(quotes, manual), snapshot.Revision);
        var result = quotes.UpdateState == MarketUpdateState.Busy ? updated : Record(updated, start, cancellation);
        EnsureCurrent(result);
        return result;
    }

    private void IncludeUnsupported(IEnumerable<string?> candidates, Dictionary<string, QuoteStatus> manual)
    {
        foreach (var (symbol, support) in market.ReadLocalSupport(candidates))
            if (support.Availability == MarketSupport.Unsupported)
                manual.TryAdd(symbol, QuoteStatus.Unavailable);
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

    private static MarketSnapshot IncludeManual(MarketSnapshot market, Dictionary<string, QuoteStatus> manual)
    {
        if (manual.Count == 0)
            return market;
        var combined = new Dictionary<string, QuoteStatus>(market.Quotes, StringComparer.Ordinal);
        var earlier = new Dictionary<string, QuoteStatus>(market.EarlierQuotes, StringComparer.Ordinal);
        foreach (var (symbol, quote) in manual)
        {
            earlier.Remove(symbol);
            combined[symbol] = quote;
        }
        return market with
        {
            Quotes = new ReadOnlyDictionary<string, QuoteStatus>(combined),
            EarlierQuotes = new ReadOnlyDictionary<string, QuoteStatus>(earlier),
            ManualOnlySymbols = manual.Keys.ToImmutableHashSet(StringComparer.Ordinal)
        };
    }
}

public sealed class PortfolioSnapshotOutdatedException()
    : InvalidOperationException("The wallet changed after this portfolio assessment. Load it again.");
