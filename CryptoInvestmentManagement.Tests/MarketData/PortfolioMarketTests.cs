using System.Net;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Services.MarketData;
using Xunit;
using static CryptoInvestmentManagement.Tests.MarketData.MarketTestContext;

namespace CryptoInvestmentManagement.Tests.MarketData;

public sealed class PortfolioMarketTests
{
    [Fact]
    public async Task OfflineWithoutCacheKeepsPositionsAndCapitalAvailableBeforeAndAfterUpdate()
    {
        using var environment = new MarketTestContext();
        var service = environment.Service((_, _) => Task.FromException<HttpResponseMessage>(
            new HttpRequestException(HttpRequestError.NameResolutionError, "Synthetic failure")), out var handler);
        var positions = new[] { Coin(1, "BTC"), Coin(2, "SYN") };
        var local = service.ReadCached(["BTC", "SYN"]);
        Assert.Empty(handler.Requests);
        Assert.Equal(MarketUpdateState.Local, local.UpdateState);
        var offline = await service.RefreshAsync(["BTC", "SYN"], TestContext.Current.CancellationToken);
        Assert.Equal(MarketUpdateState.Failed, offline.UpdateState);
        Assert.Equal(MarketError.Dns, Assert.Single(offline.Failures).Error);

        foreach (var snapshot in new[] { local, offline })
        {
            var view = Calculate(positions, snapshot);
            Assert.Equal(10m, view.TotalInvested);
            Assert.Null(view.CurrentValue);
            Assert.Null(view.ValuedSubtotal);
            Assert.Equal(2, view.Positions.Count);
            Assert.Equal(0, view.ValuedPositionCount);
        }
    }

    [Fact]
    public async Task ReopeningOfflineUsesTheLastValidPriceAndShowsPartialStaleValuation()
    {
        using var environment = new MarketTestContext();
        var live = environment.Service(uri => uri.AbsolutePath == CatalogPath ? BtcCatalog()
            : Tickers(("BTCUSD", "8.10")), out _);
        var fresh = await live.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        Assert.Same(fresh, live.Reassess(fresh));
        var symbols = new[] { "BTC", "UNLISTED" };
        var disconnected = environment.Service(_ => Json("", HttpStatusCode.ServiceUnavailable), out var handler);

        Assert.Equal(QuoteAvailability.Cached, disconnected.ReadCached(symbols).ForSymbol("btc").Availability);
        environment.Clock.Advance(live.Options.QuoteLifetime);
        Assert.Equal(QuoteAvailability.Stale, live.Reassess(fresh).ForSymbol("BTC").Availability);

        var offline = await disconnected.RefreshAsync(symbols, TestContext.Current.CancellationToken);
        Assert.Equal(MarketUpdateState.Failed, offline.UpdateState);
        Assert.Equal(QuoteAvailability.Stale, offline.ForSymbol("BTC").Availability);
        Assert.Equal(QuoteAvailability.Unavailable, offline.ForSymbol("UNLISTED").Availability);
        Assert.Equal(2, handler.Requests.Length);
        Assert.Equal(fresh.ForSymbol("BTC").Price, offline.ForSymbol("BTC").Price);
        var view = Calculate([Coin(1, " btc "), Coin(2, "UNLISTED")], offline);
        Assert.Equal(1, view.ValuedPositionCount);
        Assert.Equal(10m, view.TotalInvested);
        Assert.Equal(16.2m, view.ValuedSubtotal);
        Assert.Null(view.CurrentValue);
        Assert.Null(view.TotalProfit);
        Assert.Equal(" btc ", view.Positions[0].Symbol);
    }

    [Fact]
    public async Task DuplicatePositionsReuseOneQuoteWithoutChangingTheirStoredValues()
    {
        using var environment = new MarketTestContext();
        var service = environment.Service(uri => uri.AbsolutePath == CatalogPath ? BtcCatalog()
            : Tickers(("BTCUSD", "3.123456789012")), out var handler);
        var positions = new[] { Coin(1, "BTC"), Coin(2, " btc ") };
        var snapshot = await service.RefreshAsync(positions.Select(coin => coin.Symbol), TestContext.Current.CancellationToken);
        Assert.Equal(2, handler.Requests.Length);
        Assert.Single(snapshot.Quotes);
        var view = Calculate(positions, snapshot);
        Assert.Equal(12.493827156048m, view.CurrentValue);
        Assert.Equal(10m, view.TotalInvested);
        Assert.Equal(-1.28m, view.TotalLegacyTarget);
        Assert.All(positions, coin => Assert.Equal(5m, coin.AmountInvested));
        Assert.Equal(" btc ", positions[1].Symbol);
    }

    [Fact]
    public async Task BadCacheIsReportedButDoesNotPreventAFreshQuote()
    {
        using var environment = new MarketTestContext();
        File.WriteAllText(environment.Path, "Invalid synthetic cache.");
        var service = environment.Service(uri => uri.AbsolutePath == CatalogPath ? BtcCatalog()
            : Tickers(("BTCUSD", "8.10")), out _);
        var report = await service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        Assert.Equal(8.10m, report.ForSymbol("BTC").Price!.Price);
        Assert.Equal(QuoteAvailability.Fresh, report.ForSymbol("BTC").Availability);
        Assert.Equal(MarketError.CacheUnavailable, Assert.Single(report.Failures).Error);
        Assert.Equal(8.10m, service.ReadCached(["BTC"]).ForSymbol("BTC").Price!.Price);
        Assert.Equal("Invalid synthetic cache.", File.ReadAllText(environment.Path));
    }

    [Fact]
    public async Task EmptyPortfolioRequiresNoMarketCalls()
    {
        using var environment = new MarketTestContext();
        var service = environment.Service(_ => throw new InvalidOperationException("Unexpected request"), out var handler);
        var snapshot = await service.RefreshAsync([], TestContext.Current.CancellationToken);
        Assert.Empty(handler.Requests);
        Assert.Empty(snapshot.Quotes);
        Assert.Equal(MarketUpdateState.Local, snapshot.UpdateState);
        Assert.Equal(0m, Calculate([], snapshot).TotalInvested);
    }

    [Fact]
    public async Task LosingTheStablecoinRateDoesNotReplaceThePreviousValidUsdPrice()
    {
        using var environment = new MarketTestContext();
        var includeAnchor = true;
        var service = environment.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(Market("LINKUSDT", "LINK", "USDT"), Market("USDTUSD", "USDT", "USD"))
            : includeAnchor ? Tickers(("LINKUSDT", "9"), ("USDTUSD", "0.98"))
                : Tickers(("LINKUSDT", "99")), out _);
        var fresh = await service.RefreshAsync(["LINK"], TestContext.Current.CancellationToken);
        Assert.Equal(8.82m, fresh.ForSymbol("LINK").Price!.Price);
        includeAnchor = false;
        environment.Clock.Advance(service.Options.QuoteLifetime);
        var result = await service.RefreshAsync(["LINK"], TestContext.Current.CancellationToken);
        Assert.Equal(MarketError.ConversionUnavailable, result.ForSymbol("LINK").Error);
        Assert.Equal(QuoteAvailability.Stale, result.ForSymbol("LINK").Availability);
        Assert.Equal(fresh.ForSymbol("LINK").Price, result.ForSymbol("LINK").Price);
    }

    private static PortfolioSummary Calculate(IEnumerable<Coin> positions, MarketSnapshot snapshot) =>
        PortfolioCalculator.Calculate(positions.Select(position => (position, snapshot.ForSymbol(position.Symbol).Price?.Price)));

    private static Coin Coin(int id, string symbol) => new(id, symbol, 2m, 5m, -0.64m);
}
