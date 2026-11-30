using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Services.Goals;
using CryptoInvestmentManagement.Services.Portfolio;
using CryptoInvestmentManagement.Tests.MarketData;
using CryptoInvestmentManagement.Tests.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Goals;

public sealed class GoalStorageTests
{
    private const decimal Exact = 9007199254740993.123456789m;

    [Fact]
    public void CrudPersistsMultipleNormalizedGoalsAndDatesWithExactDecimals()
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        var clock = new ControlledClock();
        var service = new FinancialGoalService(new GoalStore(files.Database, clock));
        var first = service.Create(new(GoalType.AssetQuantity, Exact, " btc ", Name: " Savings "));
        var second = service.Create(new(GoalType.AssetQuantity, 5m, "BTC"));
        var reopened = new FinancialGoalService(new GoalStore(files.Database));
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first, reopened.Get(first.Id));
        Assert.Equal(clock.GetUtcNow(), first.CreatedAtUtc);
        Assert.Equal("BTC", first.Definition.AssetSymbol);
        Assert.Equal("Savings", first.Definition.Name);
        Assert.Equal(2, reopened.GetAll().Count);

        var changed = reopened.Update(first.Id, new(GoalType.PortfolioReturn, 12.125m));
        Assert.NotNull(changed);
        Assert.Equal(first.CreatedAtUtc, changed.CreatedAtUtc);
        Assert.Equal(GoalScope.Portfolio, changed.Definition.Scope);
        Assert.Equal(12.125m, changed.Definition.Desired);
        Assert.True(reopened.Delete(second.Id));
        Assert.False(reopened.Delete(second.Id));
        Assert.Null(reopened.Get(second.Id));
        Assert.Null(reopened.Update(second.Id, new(GoalType.PortfolioValue, 1m)));
        Assert.Single(reopened.GetAll());

        using var connection = TemporaryWallet.Open(files.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal("text", TemporaryWallet.Scalar(connection, "SELECT typeof(Desired) FROM TB_FINANCIAL_GOALS"));
    }

    [Fact]
    public void LegacyPositionEditsAndGoalEditsShareOneValueAndPreserveTheGoalIdentity()
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        var store = new GoalStore(files.Database);
        var position = new Coin(0, "BTC", 0.05m, 4000m, 6000m);
        files.Service.InsertCoin(position);

        var linked = Assert.Single(store.GetAll());
        Assert.True(linked.IsLegacy);
        Assert.Equal(GoalType.PositionValue, linked.Definition.Type);
        Assert.Equal(position.Id, linked.Definition.PositionId);
        Assert.Equal(6000m, linked.Definition.Desired);

        var named = store.Update(linked.Id, linked.Definition with { Name = "Legacy", Desired = Exact });
        Assert.NotNull(named);
        Assert.Equal(Exact, files.Service.GetCoinById(position.Id)!.TargetProfitPrice);
        position.TargetProfitPrice = 7500m;
        Assert.True(files.Service.UpdateCoin(position.Id, position));
        var reflected = Assert.Single(store.GetAll());
        Assert.Equal(linked.Id, reflected.Id);
        Assert.Equal("Legacy", reflected.Definition.Name);
        Assert.Equal(7500m, reflected.Definition.Desired);

        var independent = store.Create(new(GoalType.PositionValue, 8000m, PositionId: position.Id));
        position.TargetProfitPrice = -0.5m;
        Assert.True(files.Service.UpdateCoin(position.Id, position));
        Assert.Equal(independent, Assert.Single(store.GetAll()));
        Assert.Equal(-0.5m, files.Service.GetCoinById(position.Id)!.TargetProfitPrice);

        position.TargetProfitPrice = 6000m;
        Assert.True(files.Service.UpdateCoin(position.Id, position));
        Assert.True(store.Delete(Assert.Single(store.GetAll(), goal => goal.IsLegacy).Id));
        Assert.Equal(0m, files.Service.GetCoinById(position.Id)!.TargetProfitPrice);
        Assert.Equal(independent, Assert.Single(store.GetAll()));
        files.Database.ValidateCurrent();
    }

    [Fact]
    public void DeletingAPositionRetainsItsGoalsAndExplicitReassignmentDoesNotOverwriteAnotherLegacyTarget()
    {
        using var files = new TemporaryWallet();
        using var market = new MarketTestContext();
        files.Database.InitializeNew();
        var first = new Coin(0, "BTC", 1m, 2m, 3m);
        var second = new Coin(0, "BTC", 1m, 2m, 7m);
        files.Service.InsertCoin(first);
        files.Service.InsertCoin(second);
        var store = new GoalStore(files.Database);
        var linked = Assert.Single(store.GetAll(), goal => goal.Definition.PositionId == first.Id);
        var independent = store.Create(new(GoalType.PositionReturn, 10m, PositionId: first.Id));

        Assert.True(files.Service.DeleteCoin(first.Id));
        Assert.Equal(3, store.GetAll().Count);
        var marketService = market.Service(_ => throw new InvalidOperationException("Goal evaluation must not use HTTP."), out var requests);
        var portfolio = new PortfolioService(files.Service, marketService);
        var state = FinancialGoalService.Evaluate([linked, independent], portfolio.Load());
        Assert.All(state, goal => Assert.Equal(GoalState.MissingPosition, goal.State));
        Assert.Empty(requests.Requests);

        Assert.True(store.Update(linked.Id, linked.Definition with { Name = "Orphan" })!.IsLegacy);
        Assert.Throws<KeyNotFoundException>(() => store.Create(new(GoalType.PositionValue, 10m, PositionId: first.Id)));
        Assert.Throws<KeyNotFoundException>(() => store.Update(independent.Id, independent.Definition with { PositionId = 999 }));
        var moved = store.Update(linked.Id, linked.Definition with { PositionId = second.Id });
        Assert.NotNull(moved);
        Assert.False(moved.IsLegacy);
        Assert.Equal(linked.Id, moved.Id);
        Assert.Equal(7m, files.Service.GetCoinById(second.Id)!.TargetProfitPrice);
        Assert.True(store.Delete(independent.Id));
        files.Database.ValidateCurrent();
    }

    [Fact]
    public void ARemovedAssetCanUseTheLastPreviouslyObservedQuoteWithoutChangingTheMarketRequestScope()
    {
        using var files = new TemporaryWallet();
        using var network = new MarketTestContext();
        files.Database.InitializeNew();
        var coin = new Coin(0, "BTC", 1m, 20m, 0m);
        files.Service.InsertCoin(coin);
        var now = network.Clock.GetUtcNow();
        network.Cache.Save([new("BTC", "BTCUSD", 40m, now, now)]);
        var market = network.Service(_ => throw new InvalidOperationException("Unexpected network."), out var requests);
        var portfolio = new PortfolioService(files.Service, market);
        Assert.Equal(40m, portfolio.Load().Summary.CurrentValue);
        files.Service.DeleteCoin(coin.Id);

        var store = new GoalStore(files.Database);
        var price = store.Create(new(GoalType.AssetQuote, 35m, "BTC"));
        var units = store.Create(new(GoalType.AssetQuantity, 2m, "BTC"));
        var empty = portfolio.Load();
        Assert.Empty(empty.Market.Quotes);
        var before = FinancialGoalService.Evaluate([price, units], empty);
        Assert.Equal(40m, before[0].Current);
        Assert.Equal(GoalDataQuality.Cached, before[0].Quality);
        Assert.Equal(0m, before[1].Current);

        network.Clock.Advance(market.Options.QuoteLifetime);
        var aged = Assert.Single(FinancialGoalService.Evaluate([price], portfolio.Reassess(empty)));
        Assert.True(aged.UsesStaleQuote);
        Assert.Empty(requests.Requests);
    }

    [Fact]
    public void RenamingTheTypeOfALiveLegacyGoalDetachesItAndClearsTheCompatibilityField()
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        var position = new Coin(0, "BTC", 0.05m, 4000m, 6000m);
        files.Service.InsertCoin(position);
        var store = new GoalStore(files.Database);
        var linked = Assert.Single(store.GetAll());
        var changed = store.Update(linked.Id, new(GoalType.PositionProfit, 2000m, PositionId: position.Id));
        Assert.NotNull(changed);
        Assert.False(changed.IsLegacy);
        Assert.Equal(linked.Id, changed.Id);
        Assert.Equal(0m, files.Service.GetCoinById(position.Id)!.TargetProfitPrice);
        Assert.Equal(changed, Assert.Single(store.GetAll()));
        files.Database.ValidateCurrent();
    }
}
