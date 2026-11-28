using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using CryptoInvestmentManagement.Services.MarketData;
using Xunit;
using static CryptoInvestmentManagement.Tests.MarketData.MarketTestContext;

namespace CryptoInvestmentManagement.Tests.MarketData;

public sealed class MarketProviderTests
{
    [Theory]
    [InlineData("pt-BR")]
    [InlineData("en-US")]
    public async Task RequestsDistinctSymbolsInOneBatchAndParsesInvariantExactUsd(string culture)
    {
        using var environment = new MarketTestContext();
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            var service = environment.Service(uri => uri.AbsolutePath == CatalogPath
                ? Catalog(Market("BTCUSD", "BTC", "USD"), Market("SOLUSD", "SOL", "USD"), Market("USDTUSD", "USDT", "USD"))
                : Tickers(("BTCUSD", "9007199254740993.123456789"), ("SOLUSD", "0.00000000123456789123456789"), ("USDTUSD", "0.987654321")), out var handler);
            var result = await service.RefreshAsync([" btc ", "BTC", "sOl", "USDT", null, " "], TestContext.Current.CancellationToken);
            Assert.Equal(new[] { CatalogPath, TickerPath }, handler.Requests.Select(uri => uri.AbsolutePath));
            Assert.All(handler.Requests, uri =>
            {
                Assert.Equal(Host, uri.Host);
                Assert.Contains("symbolStatus=TRADING", uri.Query);
                Assert.DoesNotContain("BTC", uri.Query);
            });
            Assert.Equal(MarketUpdateState.Updated, result.UpdateState);
            Assert.Equal(3, result.Quotes.Count);
            Assert.Equal(9007199254740993.123456789m, result.ForSymbol("BTC").Price!.Price);
            Assert.Equal(0.00000000123456789123456789m, result.ForSymbol("SOL").Price!.Price);
            Assert.Equal(0.987654321m, result.ForSymbol("USDT").Price!.Price);
            Assert.All(result.Quotes.Values, quote =>
            {
                Assert.Equal(QuoteAvailability.Fresh, quote.Availability);
                Assert.Null(quote.Price!.UsdPerUsdt);
                Assert.Equal(environment.Clock.GetUtcNow(), quote.Price.RetrievedAtUtc);
            });
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public async Task ReusesTheCatalogAndReadsOneTickerSnapshotForManyPositions()
    {
        using var environment = new MarketTestContext();
        var symbols = Enumerable.Range(1, 110).Select(index => $"SYN{index}").ToArray();
        var service = environment.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(symbols.Select(symbol => Market(symbol + "USD", symbol, "USD")).ToArray())
            : Tickers(symbols.Select(symbol => (symbol + "USD", "1")).ToArray()), out var handler);
        var first = await service.RefreshAsync(symbols.Concat(symbols), TestContext.Current.CancellationToken);
        Assert.Equal(symbols.Length, first.Quotes.Count);
        Assert.Equal(MarketUpdateState.Updated, first.UpdateState);
        environment.Clock.Advance(service.Options.QuoteLifetime);
        await service.RefreshAsync(symbols, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { CatalogPath, TickerPath, TickerPath }, handler.Requests.Select(uri => uri.AbsolutePath));
        environment.Clock.Advance(service.Options.CatalogLifetime);
        await service.RefreshAsync(symbols, TestContext.Current.CancellationToken);
        Assert.Equal(2, handler.Requests.Count(uri => uri.AbsolutePath == CatalogPath));
    }

    [Fact]
    public async Task ResolvesBaseAndQuoteThroughSpotMetadataAndRejectsAmbiguousMarkets()
    {
        using var environment = new MarketTestContext();
        var service = environment.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(Market("COLLISIONUSD", "COLLISIONU", "SD"),
                Market("ACTUALUSD", "COLLISION", "USD"),
                Market("AMBUSD", "AMB", "USD"), Market("AMBOTHERUSD", "AMB", "USD"),
                Market("ALIASUSD", "ALIAS", "USD"), Market("ALIASUSD", "ALIA", "SUSD"),
                Market("HALTUSD", "HALT", "USD", status: "HALT"),
                Market("DERIVUSD", "DERIV", "USD", spot: false),
                Market("LISTEDUSD", "LISTED", "USD"),
                Market("DUPUSD", "DUP", "USD"))
            : Tickers(("COLLISIONUSD", "99"), ("ACTUALUSD", "5"), ("AMBUSD", "20"),
                ("ALIASUSD", "30"), ("HALTUSD", "100"), ("DERIVUSD", "200"), ("DUPUSD", "2"), ("DUPUSD", "3")), out _);
        var result = await service.RefreshAsync(["COLLISION", "AMB", "ALIAS", "HALT", "DERIV", "DUP", "UNKNOWN", "LISTED"], TestContext.Current.CancellationToken);
        Assert.Equal("ACTUALUSD", result.ForSymbol("COLLISION").Price!.Pair);
        Assert.Equal(5m, result.ForSymbol("COLLISION").Price!.Price);
        Assert.Equal(MarketError.Ambiguous, result.ForSymbol("AMB").Error);
        Assert.Equal(MarketError.Ambiguous, result.ForSymbol("ALIAS").Error);
        Assert.Equal(MarketError.Ambiguous, result.ForSymbol("DUP").Error);
        Assert.All(new[] { "HALT", "DERIV", "UNKNOWN" }, symbol => Assert.Equal(MarketError.MissingPair, result.ForSymbol(symbol).Error));
        Assert.Equal(MarketError.NotFound, result.ForSymbol("LISTED").Error);
        Assert.Equal(MarketUpdateState.Partial, result.UpdateState);
    }

    [Fact]
    public async Task UnknownAssetsRequireNoTickerRequest()
    {
        using var environment = new MarketTestContext();
        var service = environment.Service(_ => BtcCatalog(), out var handler);
        var result = await service.RefreshAsync(["MISSING", "USD", "INVALID SPACE"], TestContext.Current.CancellationToken);
        Assert.Equal(CatalogPath, Assert.Single(handler.Requests).AbsolutePath);
        Assert.Equal(MarketError.MissingPair, result.ForSymbol("MISSING").Error);
        Assert.Equal(QuoteAvailability.Unavailable, result.ForSymbol("INVALID SPACE").Availability);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"symbols\":{}}")]
    [InlineData("{\"symbols\":[]}")]
    [InlineData("{\"symbols\":[null,{\"symbol\":\"BTCUSD\"}]}")]
    [InlineData("{")]
    public async Task RejectsEmptyOrMalformedCatalog(string body)
    {
        using var environment = new MarketTestContext();
        var service = environment.Service(_ => Json(body), out var handler);
        var result = await service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        Assert.Equal(QuoteAvailability.Unavailable, result.ForSymbol("BTC").Availability);
        Assert.Equal(MarketError.InvalidResponse, Assert.Single(result.Failures).Error);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("[null,{}]")]
    [InlineData("[{")]
    [InlineData("{\"code\":-1121,\"msg\":\"Invalid symbol\"}")]
    public async Task RejectsEmptyOrMalformedTickerWithoutChangingTheCatalog(string body)
    {
        using var environment = new MarketTestContext();
        var requests = 0;
        var service = environment.Service(uri => uri.AbsolutePath == CatalogPath ? BtcCatalog()
            : ++requests == 1 ? Json(body) : Tickers(("BTCUSD", "11")), out var handler);
        var result = await service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        Assert.Equal(MarketError.InvalidResponse, Assert.Single(result.Failures).Error);
        Assert.Null(result.ForSymbol("BTC").Price);
        Assert.Equal(11m, (await service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken)).ForSymbol("BTC").Price!.Price);
        Assert.Equal(3, handler.Requests.Length);
    }

    [Theory]
    [InlineData("\"0\"")]
    [InlineData("\"-1.3\"")]
    [InlineData("\"1,23\"")]
    [InlineData("\"0.00000000000000000000000000001\"")]
    [InlineData("\"79228162514264337593543950336\"")]
    [InlineData("\"0.12345678901234567890123456789\"")]
    [InlineData("null")]
    [InlineData("2")]
    [InlineData("{}")]
    public async Task RejectsPricesOutsideTheExactPositiveDecimalContract(string price)
    {
        using var environment = new MarketTestContext();
        var service = environment.Service(uri => uri.AbsolutePath == CatalogPath ? BtcCatalog()
            : Json("[{\"symbol\":\"BTCUSD\",\"price\":" + price + "}]"), out _);
        var result = await service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        Assert.Equal(MarketError.InvalidPrice, result.ForSymbol("BTC").Error);
        Assert.Null(result.ForSymbol("BTC").Price);
    }

    [Fact]
    public async Task PrefersDirectUsdAndUsesOnlyTheObservedBinanceStablecoinPrice()
    {
        using var environment = new MarketTestContext();
        var service = environment.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(Market("BTCUSD", "BTC", "USD"), Market("BTCUSDT", "BTC", "USDT"),
                Market("XRPUSDT", "XRP", "USDT"), Market("USDTUSD", "USDT", "USD"))
            : Tickers(("BTCUSD", "123.456"), ("BTCUSDT", "150"), ("XRPUSDT", "2.125"), ("USDTUSD", "0.96")), out _);
        var result = await service.RefreshAsync(["BTC", "XRP", "USDT"], TestContext.Current.CancellationToken);
        Assert.Equal(123.456m, result.ForSymbol("BTC").Price!.Price);
        Assert.Equal(0.96m, result.ForSymbol("USDT").Price!.Price);
        var xrp = result.ForSymbol("XRP").Price!;
        Assert.Equal(2.04m, xrp.Price);
        Assert.Equal("XRPUSDT", xrp.Pair);
        Assert.Equal("USDTUSD", xrp.ConversionPair);
        Assert.Equal(0.96m, xrp.UsdPerUsdt);
        Assert.Equal(xrp, environment.Cache.Read(new HashSet<string> { "XRP" }).Single());
    }

    [Fact]
    public async Task ConvertsWithTheInverseMarketWhenThatIsTheOnlyFiatAnchor()
    {
        using var environment = new MarketTestContext();
        var service = environment.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(Market("LINKUSDT", "LINK", "USDT"), Market("USDUSDT", "USD", "USDT"))
            : Tickers(("LINKUSDT", "10"), ("USDUSDT", "1.25")), out _);
        var result = await service.RefreshAsync(["LINK", "USDT"], TestContext.Current.CancellationToken);
        Assert.Equal(8m, result.ForSymbol("LINK").Price!.Price);
        Assert.Equal("USDUSDT", result.ForSymbol("LINK").Price!.ConversionPair);
        Assert.Equal(0.8m, result.ForSymbol("USDT").Price!.Price);
    }

    [Fact]
    public async Task UsesAnAvailableUsdtPairWhenTheDirectTickerIsMissing()
    {
        using var environment = new MarketTestContext();
        var service = environment.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(Market("BTCUSD", "BTC", "USD"), Market("BTCUSDT", "BTC", "USDT"), Market("USDTUSD", "USDT", "USD"))
            : Tickers(("BTCUSDT", "12.345678901"), ("USDTUSD", "0.95")), out _);
        var result = await service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        var quote = result.ForSymbol("BTC").Price!;
        Assert.Equal(12.345678901m * 0.95m, quote.Price);
        Assert.Equal("BTCUSDT", quote.Pair);
        Assert.Equal("USDTUSD", quote.ConversionPair);
    }

    [Fact]
    public async Task AnAmbiguousStablecoinTickerCannotBeAppliedToAnyConvertedPosition()
    {
        using var environment = new MarketTestContext();
        var service = environment.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(Market("ETHUSD", "ETH", "USD"), Market("LINKUSDT", "LINK", "USDT"), Market("USDTUSD", "USDT", "USD"))
            : Tickers(("ETHUSD", "8"), ("LINKUSDT", "42"), ("USDTUSD", "0.95"), ("USDTUSD", "0.94")), out _);
        var result = await service.RefreshAsync(["ETH", "LINK", "USDT"], TestContext.Current.CancellationToken);
        Assert.Equal(8m, result.ForSymbol("ETH").Price!.Price);
        Assert.Equal(MarketError.Ambiguous, result.ForSymbol("LINK").Error);
        Assert.Equal(MarketError.Ambiguous, result.ForSymbol("USDT").Error);
        Assert.Equal(MarketUpdateState.Partial, result.UpdateState);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1,02")]
    [InlineData("2")]
    [InlineData(null)]
    public async Task LeavesUsdtQuoteUnavailableWhenConversionIsInvalidOrOverflows(string? rate)
    {
        using var environment = new MarketTestContext();
        var service = environment.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(Market("ETHUSDT", "ETH", "USDT"), Market("USDTUSD", "USDT", "USD"))
            : rate is null ? Tickers(("ETHUSDT", "79228162514264337593543950335"))
                : Tickers(("ETHUSDT", "79228162514264337593543950335"), ("USDTUSD", rate)), out _);
        var result = await service.RefreshAsync(["ETH"], TestContext.Current.CancellationToken);
        Assert.Null(result.ForSymbol("ETH").Price);
        Assert.Equal(MarketError.ConversionUnavailable, result.ForSymbol("ETH").Error);
    }

    [Theory]
    [InlineData(401, MarketError.Unauthorized, 1)]
    [InlineData(403, MarketError.Forbidden, 1)]
    [InlineData(404, MarketError.NotFound, 1)]
    [InlineData(451, MarketError.Forbidden, 1)]
    [InlineData(400, MarketError.Http, 1)]
    [InlineData(502, MarketError.Server, 2)]
    [InlineData(408, MarketError.Timeout, 2)]
    public async Task ClassifiesHttpStatusAndRetriesOnlyTransientFailures(int code, MarketError error, int attempts)
    {
        using var environment = new MarketTestContext();
        var service = environment.Service(_ => Json("", (HttpStatusCode)code), out var handler);
        var result = await service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        Assert.Equal(attempts, handler.Requests.Length);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(error, failure.Error);
        Assert.Equal((HttpStatusCode)code, failure.Status);
    }

    [Fact]
    public async Task WaitsForShortRetryAfterBeforeTheSingleRecoveryAttempt()
    {
        using var environment = new MarketTestContext();
        var calls = 0;
        var service = environment.Service(uri =>
        {
            if (uri.AbsolutePath == TickerPath)
                return Tickers(("BTCUSD", "8"));
            if (++calls > 1)
                return BtcCatalog();
            var response = Json("", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(environment.Clock.GetUtcNow().AddSeconds(2));
            return response;
        }, out var handler);
        var pending = service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        environment.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Single(handler.Requests);
        environment.Clock.Advance(TimeSpan.FromSeconds(1));
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.Equal(new[] { CatalogPath, CatalogPath, TickerPath }, handler.Requests.Select(uri => uri.AbsolutePath));
        Assert.Equal(8m, result.ForSymbol("BTC").Price!.Price);
    }
}
