using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;
using CryptoInvestmentManagement.Tests.MarketData;
using CryptoInvestmentManagement.Tests.Storage;
using Xunit;
using static CryptoInvestmentManagement.Tests.MarketData.MarketTestContext;

namespace CryptoInvestmentManagement.Tests.Portfolio;

public sealed class PortfolioServiceTests
{
    [Fact]
    public async Task LoadReturnsLocalDataAndRefreshProducesAnIndependentCalculatedSnapshot()
    {
        using var files = new TemporaryWallet();
        using var network = new MarketTestContext();
        files.Database.InitializeNew();
        files.Service.InsertCoin(new Coin(0, "BTC", 2m, 5m, -1m));
        var market = network.Service(uri => uri.AbsolutePath == CatalogPath ? BtcCatalog()
            : Tickers(("BTCUSD", "3")), out var requests);
        var portfolio = new PortfolioService(files.Service, market);

        var local = portfolio.Load();
        Assert.Equal(5m, local.Summary.TotalInvested);
        Assert.Null(local.Summary.CurrentValue);
        Assert.Empty(requests.Requests);
        var fresh = await portfolio.RefreshAsync(local, TestContext.Current.CancellationToken);
        Assert.Equal(6m, fresh.Summary.CurrentValue);
        Assert.Equal(1m, fresh.Summary.TotalProfit);
        Assert.Equal(QuoteAvailability.Fresh, fresh.Market.ForSymbol("BTC").Availability);
        Assert.Null(local.Summary.Positions.Single().UnitPriceUsd);
        Assert.Equal(2, requests.Requests.Length);

        Assert.Same(fresh, portfolio.Reassess(fresh));
        network.Clock.Advance(market.Options.QuoteLifetime);
        var stale = portfolio.Reassess(fresh);
        Assert.True(stale.HasStalePrices);
        Assert.Same(fresh.Summary, stale.Summary);
        Assert.Equal(QuoteAvailability.Stale, stale.Market.ForSymbol("BTC").Availability);
        Assert.Equal(2, requests.Requests.Length);
    }

    [Fact]
    public async Task CancellingRefreshLeavesTheLocalPortfolioSnapshotUsable()
    {
        using var files = new TemporaryWallet();
        using var network = new MarketTestContext();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        files.Database.InitializeNew();
        files.Service.InsertCoin(new Coin(0, "BTC", 2m, 5m, 0m));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var market = network.Service(async (_, token) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return BtcCatalog();
        }, out var handler);
        var portfolio = new PortfolioService(files.Service, market);
        var local = portfolio.Load();
        var refresh = portfolio.RefreshAsync(local, request.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        request.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        Assert.Equal(5m, local.Summary.TotalInvested);
        Assert.Null(local.Summary.CurrentValue);
        Assert.Single(handler.Requests);
    }
}
