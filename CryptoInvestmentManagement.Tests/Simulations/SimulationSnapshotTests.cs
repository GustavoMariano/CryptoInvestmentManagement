using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Simulations;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;
using CryptoInvestmentManagement.Tests.MarketData;
using CryptoInvestmentManagement.Tests.Storage;
using Xunit;
using static CryptoInvestmentManagement.Tests.MarketData.MarketTestContext;

namespace CryptoInvestmentManagement.Tests.Simulations;

public sealed class SimulationSnapshotTests
{
    [Fact]
    public void LoadsReferencesWithoutNetworkAndSimulationsLeaveWalletAndCacheUnchanged()
    {
        using var files = new TemporaryWallet();
        using var network = new MarketTestContext();
        files.Database.InitializeNew();
        files.Service.InsertCoin(new Coin(0, " BTC ", 2m, 4m, 10m));
        files.Service.InsertCoin(new Coin(0, "btc", 1m, 3m, 20m));
        files.Service.InsertCoin(new Coin(0, "UNKNOWN", 3m, 6m, 30m));
        var now = network.Clock.GetUtcNow();
        network.Cache.Save([new MarketPrice("BTC", "BTCUSD", 4m, now, now)]);
        var market = network.Service(_ => throw new InvalidOperationException("Offline simulation requested HTTP."), out var handler);
        var walletHash = TemporaryWallet.Fingerprint(files.DatabasePath);
        var cacheHash = TemporaryWallet.Fingerprint(network.Path);

        var snapshot = new PortfolioService(files.Service, market).Load();
        var inputs = snapshot.GetSimulationPositions();
        Assert.Equal(3, inputs.Count);
        Assert.All(inputs.Where(position => position.ResolvedAsset == "BTCUSD"), position =>
        {
            Assert.Equal(4m, position.ReferencePriceUsd);
            Assert.Equal(4m, PositionSimulator.FutureValue(position.Amounts, 5m, position.ReferencePriceUsd).Value?.ReferenceValueUsd / position.Amounts.Quantity);
        });
        Assert.Equal(2, inputs.Count(position => position.ResolvedAsset == "BTCUSD"));
        var unresolved = Assert.Single(inputs, position => position.ResolvedAsset is null);
        Assert.Null(unresolved.ReferencePriceUsd);

        var projection = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithAssetPrices(inputs,
            new Dictionary<string, decimal> { ["BTCUSD"] = 5m }).Value);
        Assert.Equal(15m, projection.Projected.ValuedSubtotalUsd);
        Assert.Null(projection.Projected.ValueUsd);
        Assert.Equal(12m, snapshot.Summary.ValuedSubtotal);
        Assert.Equal(walletHash, TemporaryWallet.Fingerprint(files.DatabasePath));
        Assert.Equal(cacheHash, TemporaryWallet.Fingerprint(network.Path));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AnAmbiguousLiveResolutionDoesNotGroupIdenticallyNamedPositions()
    {
        using var files = new TemporaryWallet();
        using var network = new MarketTestContext();
        files.Database.InitializeNew();
        files.Service.InsertCoin(new Coin(0, "AMB", 1m, 4m, 0m));
        files.Service.InsertCoin(new Coin(0, "AMB", 2m, 8m, 0m));
        var now = network.Clock.GetUtcNow();
        network.Cache.Save([new MarketPrice("AMB", "OLDUSD", 7m, now, now)]);
        var market = network.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(Market("FIRSTUSD", "AMB", "USD"), Market("SECONDUSD", "AMB", "USD"))
            : Tickers(("FIRSTUSD", "10"), ("SECONDUSD", "20")), out var handler);
        var service = new PortfolioService(files.Service, market);
        var snapshot = await service.RefreshAsync(service.Load(), TestContext.Current.CancellationToken);
        Assert.Equal(MarketError.Ambiguous, snapshot.Market.ForSymbol("AMB").Error);
        var requestCount = handler.Requests.Length;

        var inputs = snapshot.GetSimulationPositions();
        Assert.All(inputs, position =>
        {
            Assert.Null(position.ResolvedAsset);
            Assert.Equal(7m, position.ReferencePriceUsd);
        });
        var projection = PortfolioSimulator.WithAssetPrices(inputs, new Dictionary<string, decimal> { ["OLDUSD"] = 99m },
            new Dictionary<int, decimal> { [0] = 5m }).Value;
        Assert.NotNull(projection);
        Assert.Equal(5m, projection.Positions[0].ProjectedPriceUsd);
        Assert.Null(projection.Positions[1].ProjectedPriceUsd);
        Assert.Equal(requestCount, handler.Requests.Length);
    }
}
