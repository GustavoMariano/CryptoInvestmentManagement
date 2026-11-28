using System.Net;
using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Services.MarketData;

public enum QuoteAvailability { Fresh, Cached, Stale, Unavailable }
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

    public string DisplayState => Price is not null ? Availability.ToString() : Error switch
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
    public QuoteStatus ForSymbol(string? symbol) => MarketPrice.NormalizeSymbol(symbol) is { } key &&
        Quotes.TryGetValue(key, out var quote) ? quote : QuoteStatus.Unavailable;
}
