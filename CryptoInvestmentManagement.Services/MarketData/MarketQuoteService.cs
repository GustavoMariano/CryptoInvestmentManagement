using System.Collections.ObjectModel;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Cache;
using CryptoInvestmentManagement.Services.ApiServices;
using Microsoft.Data.Sqlite;

namespace CryptoInvestmentManagement.Services.MarketData;

public sealed class MarketQuoteService
{
    private readonly MarketQuoteCache _cache;
    private readonly TimeProvider _clock;
    private readonly BinanceApiService _binance;
    private readonly HttpClient _http;
    private readonly Dictionary<string, MarketPrice> _memory = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ambiguous = new(StringComparer.Ordinal);
    private int _refreshing;

    public MarketQuoteService(HttpClient http, MarketQuoteCache cache, MarketQuoteOptions? options = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(cache);
        Options = options ?? new MarketQuoteOptions();
        Options.Validate();
        _http = http;
        _cache = cache;
        _clock = clock ?? TimeProvider.System;
        _binance = new BinanceApiService(new MarketHttpClient(http, _clock, Options), _clock, Options.CatalogLifetime);
    }

    public MarketQuoteOptions Options { get; }

    internal BinanceHistoricalRates BeginHistoricalLookup() =>
        new(new MarketHttpClient(_http, _clock, Options with
        {
            RequestSpacing = Options.RequestSpacing <= TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromMilliseconds(180)
        }));

    public MarketSnapshot ReadCached(IEnumerable<string?> symbols) =>
        BuildSnapshot(Normalize(symbols), new BinanceQuotes(), MarketUpdateState.Local, []);

    public MarketSnapshot ReadLocalCatalog()
    {
        List<MarketFailure> failures = [];
        var prices = ReadCache(_cache.ReadAll, failures).ToDictionary(price => price.Symbol, StringComparer.Ordinal);
        var now = _clock.GetUtcNow();
        Dictionary<string, QuoteStatus> quotes;
        lock (_memory)
        {
            KeepNewest(prices, _memory.Values);
            quotes = prices.ToDictionary(pair => pair.Key, pair => StoredQuote(pair.Value, now), StringComparer.Ordinal);
            foreach (var symbol in _ambiguous)
                quotes[symbol] = new QuoteStatus(null, QuoteAvailability.Unavailable, MarketError.Ambiguous);
        }
        return new MarketSnapshot(new ReadOnlyDictionary<string, QuoteStatus>(quotes), MarketUpdateState.Local, failures.AsReadOnly());
    }

    public IReadOnlyDictionary<string, LocalMarketSupport> ReadLocalSupport(IEnumerable<string?> symbols)
    {
        var keys = Normalize(symbols);
        var support = _binance.ReadLocalSupport(keys);
        var cached = ReadLocalCatalog();
        foreach (var symbol in keys)
        {
            var known = support.GetValueOrDefault(symbol);
            var quote = cached.ForSymbol(symbol);
            if (known.Evidence == MarketSupportEvidence.AmbiguousCatalog || known.Availability == MarketSupport.Unsupported)
                continue;
            if (quote.Error == MarketError.Ambiguous)
                support[symbol] = new(MarketSupport.Unknown, MarketSupportEvidence.AmbiguousQuote);
            else if (known.Evidence == MarketSupportEvidence.None && quote.Availability == QuoteAvailability.Cached &&
                quote.Price is { IsValid: true })
                support[symbol] = new(MarketSupport.Supported, MarketSupportEvidence.CachedQuote);
            else
                support[symbol] = known;
        }
        return new ReadOnlyDictionary<string, LocalMarketSupport>(support);
    }

    public MarketSnapshot Reassess(MarketSnapshot snapshot)
    {
        var now = _clock.GetUtcNow();
        var quotes = Age(snapshot.Quotes, now);
        var earlier = Age(snapshot.EarlierQuotes, now);
        return ReferenceEquals(quotes, snapshot.Quotes) && ReferenceEquals(earlier, snapshot.EarlierQuotes)
            ? snapshot : snapshot with { Quotes = quotes, EarlierQuotes = earlier };
    }

    private IReadOnlyDictionary<string, QuoteStatus> Age(IReadOnlyDictionary<string, QuoteStatus> source, DateTimeOffset now)
    {
        var expired = source.Where(pair => pair.Value.Availability != QuoteAvailability.Stale &&
            pair.Value.Price is { } price && !IsFreshAt(now, price)).ToArray();
        if (expired.Length == 0)
            return source;

        var quotes = new Dictionary<string, QuoteStatus>(source, StringComparer.Ordinal);
        foreach (var (symbol, status) in expired)
            quotes[symbol] = status with { Availability = QuoteAvailability.Stale };
        return new ReadOnlyDictionary<string, QuoteStatus>(quotes);
    }

    public async Task<MarketSnapshot> RefreshAsync(IEnumerable<string?> symbols, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var keys = Normalize(symbols);
        if (keys.Count == 0)
            return BuildSnapshot(keys, new BinanceQuotes(), MarketUpdateState.Local, []);
        if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0)
            return BuildSnapshot(keys, new BinanceQuotes(), MarketUpdateState.Busy, []);

        try
        {
            using var budget = new CancellationTokenSource(Options.RefreshTimeout, _clock);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, budget.Token);
            BinanceQuotes result;
            try
            {
                result = await _binance.GetAsync(keys, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException error) when (!cancellation.IsCancellationRequested)
            {
                result = new BinanceQuotes { Failure = new MarketFailure(MarketError.Timeout, Cause: error) };
            }

            cancellation.ThrowIfCancellationRequested();
            List<MarketFailure> failures = result.Failure is { } failure ? [failure] : [];
            Save(result.Prices.Values, failures);
            cancellation.ThrowIfCancellationRequested();
            var update = result.Prices.Count == keys.Count ? MarketUpdateState.Updated
                : result.Prices.Count > 0 ? MarketUpdateState.Partial : MarketUpdateState.Failed;
            return BuildSnapshot(keys, result, update, failures);
        }
        finally
        {
            Volatile.Write(ref _refreshing, 0);
        }
    }

    private MarketSnapshot BuildSnapshot(IReadOnlySet<string> symbols, BinanceQuotes result,
        MarketUpdateState update, List<MarketFailure> failures)
    {
        Remember(ReadCache(() => _cache.Read(symbols), failures));

        var now = _clock.GetUtcNow();
        Dictionary<string, QuoteStatus> quotes;
        Dictionary<string, QuoteStatus> earlier;
        lock (_memory)
        {
            foreach (var (symbol, reason) in result.Errors)
                if (reason == MarketError.Ambiguous)
                    _ambiguous.Add(symbol);
            _ambiguous.ExceptWith(result.Prices.Keys);
            quotes = symbols.ToDictionary(symbol => symbol, BuildQuote, StringComparer.Ordinal);
            earlier = _memory.Keys.Concat(_ambiguous).Distinct(StringComparer.Ordinal).Where(symbol => !symbols.Contains(symbol))
                .ToDictionary(symbol => symbol, symbol => _ambiguous.Contains(symbol)
                    ? new QuoteStatus(null, QuoteAvailability.Unavailable, MarketError.Ambiguous)
                    : StoredQuote(_memory[symbol], now),
                    StringComparer.Ordinal);
        }
        return new MarketSnapshot(new ReadOnlyDictionary<string, QuoteStatus>(quotes), update, failures.AsReadOnly())
        {
            EarlierQuotes = new ReadOnlyDictionary<string, QuoteStatus>(earlier)
        };

        QuoteStatus BuildQuote(string symbol)
        {
            var error = _ambiguous.Contains(symbol) ? MarketError.Ambiguous
                : result.Errors.TryGetValue(symbol, out var reason) ? reason : result.Failure?.Error;
            if (!_memory.TryGetValue(symbol, out var quote))
                return new QuoteStatus(null, QuoteAvailability.Unavailable, error);

            var status = !IsFreshAt(now, quote) ? QuoteAvailability.Stale
                : result.Prices.TryGetValue(symbol, out var fetched) && fetched == quote ? QuoteAvailability.Fresh
                : QuoteAvailability.Cached;
            return new QuoteStatus(quote, status, status == QuoteAvailability.Fresh ? null : error);
        }
    }

    private void Save(IReadOnlyCollection<MarketPrice> prices, List<MarketFailure> failures)
    {
        Remember(prices);
        try
        {
            _cache.Save(prices);
        }
        catch (Exception error) when (IsCacheFailure(error))
        {
            AddCacheFailure(failures, error);
        }
    }

    private void Remember(IEnumerable<MarketPrice> prices)
    {
        lock (_memory)
            KeepNewest(_memory, prices);
    }

    private static void KeepNewest(Dictionary<string, MarketPrice> knownPrices, IEnumerable<MarketPrice> prices)
    {
        foreach (var price in prices)
            if (!knownPrices.TryGetValue(price.Symbol, out var known) ||
                (price.RequestedAtUtc, price.RetrievedAtUtc).CompareTo((known.RequestedAtUtc, known.RetrievedAtUtc)) > 0)
                knownPrices[price.Symbol] = price;
    }

    private QuoteStatus StoredQuote(MarketPrice price, DateTimeOffset now) =>
        new(price, IsFreshAt(now, price) ? QuoteAvailability.Cached : QuoteAvailability.Stale);

    private static IReadOnlyList<MarketPrice> ReadCache(Func<IReadOnlyList<MarketPrice>> read, List<MarketFailure> failures)
    {
        try { return read(); }
        catch (Exception error) when (IsCacheFailure(error))
        {
            AddCacheFailure(failures, error);
            return [];
        }
    }

    private bool IsFreshAt(DateTimeOffset now, MarketPrice price) =>
        now >= price.RequestedAtUtc && now - price.RequestedAtUtc < Options.QuoteLifetime;

    private static HashSet<string> Normalize(IEnumerable<string?> symbols) =>
        symbols.Select(MarketPrice.NormalizeSymbol).OfType<string>().ToHashSet(StringComparer.Ordinal);

    private static bool IsCacheFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or SqliteException or InvalidOperationException;

    private static void AddCacheFailure(List<MarketFailure> failures, Exception error)
    {
        if (!failures.Any(failure => failure.Error == MarketError.CacheUnavailable))
            failures.Add(new MarketFailure(MarketError.CacheUnavailable, Cause: error));
    }
}
