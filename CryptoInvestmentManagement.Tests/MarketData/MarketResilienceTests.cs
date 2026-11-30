using System.Net;
using System.Net.Http.Headers;
using CryptoInvestmentManagement.Services.MarketData;
using Xunit;
using static CryptoInvestmentManagement.Tests.MarketData.MarketTestContext;

namespace CryptoInvestmentManagement.Tests.MarketData;

public sealed class MarketResilienceTests
{
    [Theory]
    [InlineData(HttpRequestError.NameResolutionError, MarketError.Dns)]
    [InlineData(HttpRequestError.ConnectionError, MarketError.Connection)]
    [InlineData(HttpRequestError.InvalidResponse, MarketError.InvalidResponse)]
    public async Task PreservesTransportCause(HttpRequestError transport, MarketError expected)
    {
        using var environment = new MarketTestContext();
        var cause = new HttpRequestException(transport, "Synthetic failure");
        var service = environment.Service((_, _) => Task.FromException<HttpResponseMessage>(cause), out var handler);
        var result = await service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        var failure = Assert.Single(result.Failures);
        Assert.Same(cause, failure.Cause);
        Assert.Equal(expected, failure.Error);
        Assert.Equal(transport == HttpRequestError.InvalidResponse ? 1 : 2, handler.Requests.Length);
    }

    [Fact]
    public async Task RetriesATimedOutRequestOnceUsingTheClock()
    {
        using var environment = new MarketTestContext();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var service = environment.Service(async (uri, ct) =>
        {
            if (uri.AbsolutePath == TickerPath)
                return Tickers(("BTCUSD", "4.15"));
            if (++attempts == 1)
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            return BtcCatalog();
        }, out var handler);

        var pending = service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        environment.Clock.Advance(service.Options.RequestTimeout);
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.Equal(new[] { CatalogPath, CatalogPath, TickerPath }, handler.Requests.Select(uri => uri.AbsolutePath));
        Assert.Equal(4.15m, result.ForSymbol("BTC").Price!.Price);
    }

    [Fact]
    public async Task ExposesTimeoutCauseFromBothBoundedAttempts()
    {
        using var environment = new MarketTestContext();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var service = environment.Service(async (_, ct) =>
        {
            (Interlocked.Increment(ref attempts) == 1 ? entered : retry).TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return BtcCatalog();
        }, out var handler);
        var pending = service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        environment.Clock.Advance(service.Options.RequestTimeout);
        await retry.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        environment.Clock.Advance(service.Options.RequestTimeout);
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.Equal(2, handler.Requests.Length);
        Assert.All(handler.Requests, uri => Assert.Equal(CatalogPath, uri.AbsolutePath));
        var failure = Assert.Single(result.Failures);
        Assert.Equal(MarketError.Timeout, failure.Error);
        Assert.IsAssignableFrom<OperationCanceledException>(failure.Cause);
    }

    [Fact]
    public async Task CallerCancellationSkipsRetryAndCacheWrites()
    {
        using var environment = new MarketTestContext();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = environment.Service(async (uri, ct) =>
        {
            if (uri.AbsolutePath == CatalogPath)
                return BtcCatalog();
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Tickers(("BTCUSD", "5"));
        }, out var handler);
        var pending = service.RefreshAsync(["BTC"], caller.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            pending.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        Assert.Equal(new[] { CatalogPath, TickerPath }, handler.Requests.Select(uri => uri.AbsolutePath));
        Assert.False(File.Exists(environment.Path));
    }

    [Fact]
    public async Task WholeWaveBudgetAppliesToBothCatalogAndTicker()
    {
        using var environment = new MarketTestContext();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = environment.Service(async (uri, ct) =>
        {
            if (uri.AbsolutePath == CatalogPath)
                return BtcCatalog();
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Tickers(("BTCUSD", "8"));
        }, out var handler, Options with { RefreshTimeout = TimeSpan.FromSeconds(3), RequestTimeout = TimeSpan.FromSeconds(9) });
        var pending = service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        environment.Clock.Advance(service.Options.RefreshTimeout);
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.Equal(2, handler.Requests.Length);
        Assert.Equal(MarketUpdateState.Failed, result.UpdateState);
        Assert.Equal(MarketError.Timeout, Assert.Single(result.Failures).Error);
    }

    [Fact]
    public async Task HonorsLongRetryAfterAcrossUpdatesAndBetweenEndpoints()
    {
        using var environment = new MarketTestContext();
        var attempts = 0;
        var service = environment.Service(uri =>
        {
            if (uri.AbsolutePath == CatalogPath)
                return BtcCatalog();
            if (++attempts > 1)
                return Tickers(("BTCUSD", "42"));
            var response = Json("", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(2));
            return response;
        }, out var handler);
        var first = await service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        var second = await service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        Assert.Null(first.ForSymbol("BTC").Price);
        var limit = Assert.Single(second.Failures);
        Assert.Equal(environment.Clock.GetUtcNow().AddMinutes(2), limit.RetryAtUtc);
        Assert.Equal(2, handler.Requests.Length);
        environment.Clock.Advance(TimeSpan.FromMinutes(2));
        var third = await service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        Assert.Equal(42m, third.ForSymbol("BTC").Price!.Price);
        Assert.Equal(3, handler.Requests.Length);
    }

    [Fact]
    public async Task HonorsProviderBanWithoutRetriesAndDefersServiceUnavailable()
    {
        using var environment = new MarketTestContext();
        using var other = new MarketTestContext();
        var rateLimited = environment.Service(_ => Json("", (HttpStatusCode)418), out var banHandler);
        var result = await rateLimited.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        Assert.Equal((HttpStatusCode)418, Assert.Single(result.Failures).Status);
        await rateLimited.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        Assert.Single(banHandler.Requests);

        var suspended = other.Service(_ =>
        {
            var response = Json("", HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(3));
            return response;
        }, out var serverHandler);
        await suspended.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        var second = await suspended.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        Assert.Equal(MarketError.Server, Assert.Single(second.Failures).Error);
        Assert.Single(serverHandler.Requests);
    }

    [Fact]
    public async Task DoesNotOverlapAnActiveRefresh()
    {
        using var environment = new MarketTestContext();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = environment.Service(async (uri, ct) =>
        {
            if (uri.AbsolutePath == CatalogPath)
                return BtcCatalog();
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Tickers(("BTCUSD", "2"));
        }, out var handler);
        var first = service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        var next = await service.RefreshAsync(["BTC", "ETH"], TestContext.Current.CancellationToken);
        Assert.Equal(MarketUpdateState.Busy, next.UpdateState);
        Assert.Equal(2, handler.Requests.Length);
        release.TrySetResult();
        Assert.Equal(MarketUpdateState.Updated,
            (await first.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken)).UpdateState);
    }

    [Fact]
    public async Task LateCompletionCannotPublishOrPersistAnOlderQuote()
    {
        using var environment = new MarketTestContext();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slower = environment.Service(async (uri, ct) =>
        {
            if (uri.AbsolutePath == CatalogPath)
                return BtcCatalog();
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Tickers(("BTCUSD", "2"));
        }, out _);
        var faster = environment.Service(uri => uri.AbsolutePath == CatalogPath ? BtcCatalog()
            : Tickers(("BTCUSD", "7")), out _);
        var old = slower.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        environment.Clock.Advance(TimeSpan.FromSeconds(1));
        var current = await faster.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        environment.Clock.Advance(TimeSpan.FromSeconds(1));
        release.TrySetResult();
        var late = await old.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.Equal(7m, current.ForSymbol("BTC").Price!.Price);
        Assert.Equal(current.ForSymbol("BTC").Price, late.ForSymbol("BTC").Price);
        Assert.Equal(QuoteAvailability.Cached, late.ForSymbol("BTC").Availability);
        Assert.Equal(current.ForSymbol("BTC").Price, Assert.Single(environment.Cache.Read(new HashSet<string> { "BTC" })));
    }

    [Fact]
    public async Task SpacesSuccessiveRequestsAndHonorsCancellationWhileWaiting()
    {
        using var environment = new MarketTestContext();
        var service = environment.Service((uri, _) => Task.FromResult(uri.AbsolutePath == CatalogPath ? BtcCatalog()
            : Tickers(("BTCUSD", "1"))), out var handler, Options with { RequestSpacing = TimeSpan.FromSeconds(1) });
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var blocked = service.RefreshAsync(["BTC"], caller.Token);
        Assert.Equal(CatalogPath, Assert.Single(handler.Requests).AbsolutePath);
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            blocked.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        Assert.Single(handler.Requests);
        environment.Clock.Advance(TimeSpan.FromSeconds(1));
        await service.RefreshAsync(["BTC"], TestContext.Current.CancellationToken);
        Assert.Equal(new[] { CatalogPath, TickerPath }, handler.Requests.Select(uri => uri.AbsolutePath));
    }
}
