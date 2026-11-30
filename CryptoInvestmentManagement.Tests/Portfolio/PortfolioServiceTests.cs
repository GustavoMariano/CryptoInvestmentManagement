using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Services.Diagnostics;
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
    public async Task ARefreshFromBeforeARestoreCannotPublishEvenWithIdenticalPositions()
    {
        using var files = new TemporaryWallet();
        using var network = new MarketTestContext();
        files.Database.InitializeNew();
        files.Service.InsertCoin(new Coin(0, "BTC", 2m, 5m, 0m));
        var backup = files.PathFor("before-goal.db");
        files.Database.CreateBackup(backup);
        new GoalStore(files.Database).Create(new GoalDraft(GoalType.PortfolioValue, 100m));

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var market = network.Service(async (uri, token) =>
        {
            if (uri.AbsolutePath == CatalogPath)
                return BtcCatalog();
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return Tickers(("BTCUSD", "3"));
        }, out _);
        var portfolio = new PortfolioService(files.Service, market);
        var old = portfolio.Load();
        var refresh = portfolio.RefreshAsync(old, TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            files.Database.RestoreBackup(backup);
        }
        finally
        {
            release.TrySetResult();
        }
        var conflict = await Assert.ThrowsAsync<PortfolioSnapshotOutdatedException>(() => refresh);
        Assert.Equal(OperationError.StaleSnapshot, OperationFailure.FromException(conflict).Kind);
        Assert.False(portfolio.IsCurrent(old));
        var reloaded = portfolio.Load();
        Assert.True(portfolio.IsCurrent(reloaded));
        Assert.Equal(old.Summary.Positions.Select(item => item.Id), reloaded.Summary.Positions.Select(item => item.Id));
        Assert.Empty(new GoalStore(files.Database).GetAll());
    }

    [Fact]
    public async Task RefreshRejectsAPreviousPositionRevisionWithoutRelyingOnThePresenterToCancel()
    {
        using var files = new TemporaryWallet();
        using var network = new MarketTestContext();
        files.Database.InitializeNew();
        var coin = new Coin(0, "BTC", 2m, 5m, 0m);
        files.Service.InsertCoin(coin);
        var market = network.Service(_ => throw new InvalidOperationException("An obsolete snapshot should be rejected before HTTP."),
            out var requests);
        var portfolio = new PortfolioService(files.Service, market);
        var old = portfolio.Load();
        coin.AmountInvested = 6m;
        files.Service.UpdateCoin(coin.Id, coin);
        await Assert.ThrowsAsync<PortfolioSnapshotOutdatedException>(() => portfolio.RefreshAsync(old, TestContext.Current.CancellationToken));
        Assert.Empty(requests.Requests);
    }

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
