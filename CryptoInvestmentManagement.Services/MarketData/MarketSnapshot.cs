using System.Collections.ObjectModel;
using System.Collections.Immutable;
using System.Net;
using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Services.MarketData;

public enum QuoteAvailability { Fresh, Cached, Stale, Unavailable, Manual }
public enum MarketUpdateState { Local, Updated, Partial, Failed, Busy }
public enum MarketError
{
    Timeout, Connection, Dns, Unauthorized, Forbidden, NotFound, RateLimited, Server,
    Http, InvalidResponse, InvalidPrice, MissingPair, Ambiguous, ConversionUnavailable, CacheUnavailable
}

public sealed record MarketFailure(MarketError Error, HttpStatusCode? Status = null, Exception? Cause = null,
    DateTimeOffset? RetryAtUtc = null);

public sealed record QuoteStatus(MarketPrice? Price, QuoteAvailability Availability, MarketError? Error = null)
{
    public static QuoteStatus Unavailable { get; } = new(null, QuoteAvailability.Unavailable);

    public ManualUsdQuote? ManualQuote { get; init; }
    public decimal? PriceUsd => ManualQuote?.PriceUsd ?? Price?.Price;
    public DateTimeOffset? QuotedAtUtc => ManualQuote?.QuotedAtUtc ?? Price?.RetrievedAtUtc;
    public string? Source => ManualQuote is not null ? "Manual" : Price is not null ? "Binance" : null;

    public string DisplayState => PriceUsd.HasValue ? Availability.ToString() : Error switch
    {
        MarketError.Ambiguous => "Ambiguous Binance pair",
        MarketError.MissingPair => "No Binance pair",
        MarketError.ConversionUnavailable => "USD rate unavailable",
        _ => "Unavailable"
    };
}

public sealed record MarketSnapshot(IReadOnlyDictionary<string, QuoteStatus> Quotes, MarketUpdateState UpdateState,
    IReadOnlyList<MarketFailure> Failures)
{
    /// <summary>In-memory references from positions previously assessed in this session.</summary>
    public IReadOnlyDictionary<string, QuoteStatus> EarlierQuotes { get; init; } =
        ReadOnlyDictionary<string, QuoteStatus>.Empty;

    public ImmutableHashSet<string> ManualOnlySymbols { get; init; } = ImmutableHashSet<string>.Empty;

    public bool CanUseApiFeatures(string? symbol) =>
        MarketPrice.NormalizeSymbol(symbol) is { } key && !ManualOnlySymbols.Contains(key);

    public QuoteStatus ForSymbol(string? symbol) => MarketPrice.NormalizeSymbol(symbol) is { } key &&
        Quotes.TryGetValue(key, out var quote) ? quote : QuoteStatus.Unavailable;
}
