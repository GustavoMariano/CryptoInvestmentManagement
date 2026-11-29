using System.Net.Http;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Files;
using Xunit;

namespace CryptoInvestmentManagement.Desktop.Tests;

public sealed class DesktopServicesTests
{
    [Fact]
    public void CompositionDoesNotTouchStorageOrNetworkAndPortfolioCanLoadSyntheticCacheLocally()
    {
        using var root = new TemporaryFolder();
        var transport = new BlockingTransport();
        using var services = new DesktopServices(root.Path, transport);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));

        services.Wallet.InitializeNew();
        services.Coins.InsertCoin(new Coin(0, "BTC", 2m, 100m, 0m));
        var now = DateTimeOffset.UtcNow;
        services.Cache.Save([new MarketPrice("BTC", "BTCUSD", 60m, now, now)]);

        var portfolio = services.Portfolio.Load();
        Assert.True(services.Portfolio.IsCurrent(portfolio));
        Assert.Equal(120m, portfolio.Summary.CurrentValue);
        Assert.False(transport.Entered.Task.IsCompleted);
    }

    [Fact]
    public async Task DisposingTheDesktopLifetimeCancelsAnInFlightMarketRequest()
    {
        using var root = new TemporaryFolder();
        var transport = new BlockingTransport();
        using var services = new DesktopServices(root.Path, transport);
        services.Wallet.InitializeNew();
        services.Coins.InsertCoin(new Coin(0, "BTC", 2m, 100m, 0m));

        var lifetime = services.ShutdownToken;
        var refresh = services.Portfolio.RefreshAsync(services.Portfolio.Load(), lifetime);
        await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        services.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            refresh.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        Assert.True(lifetime.IsCancellationRequested);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public void ValidationArgumentsAcceptADedicatedTempDirectoryAndRejectLiveStorage()
    {
        using var root = new TemporaryFolder();
        Assert.Null(DesktopLaunchOptions.Parse([]).ValidationRoot);
        Assert.Equal(root.Path, DesktopLaunchOptions.Parse(["--validation-root", root.Path]).ValidationRoot);
        Assert.Throws<ArgumentException>(() => DesktopLaunchOptions.Parse(["--validation-root", LocalPaths.Root]));
        Assert.Throws<ArgumentException>(() => DesktopLaunchOptions.Parse(["--validation-root", "relative/path"]));
        Assert.Throws<ArgumentException>(() => DesktopLaunchOptions.Parse(["--validate-charts"]));
#if DEBUG
        Assert.True(DesktopLaunchOptions.Parse(["--validation-root", root.Path, "--validate-charts"]).ShowCharts);
#else
        Assert.Throws<ArgumentException>(() => DesktopLaunchOptions.Parse(["--validation-root", root.Path, "--validate-charts"]));
#endif
    }

    private sealed class BlockingTransport : HttpMessageHandler
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The test transport can only complete by cancellation.");
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
