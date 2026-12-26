using System.Net;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Mobile.Resources.Localization;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using CryptoInvestmentManagement.Services.Portfolio;
using Xunit;

namespace CryptoInvestmentManagement.Tests.MobileFoundation;

public sealed class MobileFoundationTests
{
    [Fact]
    public async Task FailedForegroundRunDoesNotPoisonSubsequentActivation()
    {
        var seen = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new InvalidOperationException("Synthetic platform failure");
        var runs = 0;
        await using var cycle = new ForegroundCycle(_ =>
        {
            if (Interlocked.Increment(ref runs) == 1)
                throw failure;
            resumed.TrySetResult();
            return Task.CompletedTask;
        }, error => seen.TrySetResult(error));

        var timeout = TimeSpan.FromSeconds(5);
        var token = TestContext.Current.CancellationToken;
        cycle.Start();
        Assert.Same(failure, await seen.Task.WaitAsync(timeout, token));
        cycle.Stop();
        cycle.Start();
        await resumed.Task.WaitAsync(timeout, token);
        Assert.Equal(2, runs);
    }
    [Fact]
    public void ProductionAndDiagnosticsHaveIndependentWalletsAndSettings()
    {
        using var scratch = new Scratch();
        var production = new MobileStorage(scratch.Path);
        var diagnostics = new MobileStorage(scratch.Path, diagnostics: true);
        var settings = new LocalSettingsStore(production.Settings);
        settings.Save(new LocalSettings(AutoRefreshEnabled: false, AutoRefreshMinutes: 15));
        var updated = settings.Update(current => current with
        {
            Theme = DesktopTheme.Light,
            Language = LocalSettings.BrazilianPortugueseLanguage
        });

        Assert.Equal(Path.Combine(scratch.Path, "CIM", "Data", "CIM.db"), production.Wallet);
        Assert.Equal(Path.Combine(scratch.Path, "CIM-M002", "Data", "CIM.db"), diagnostics.Wallet);
        Assert.NotEqual(production.Quotes, diagnostics.Quotes);
        Assert.NotEqual(production.Logs, diagnostics.Logs);
        Assert.False(updated.AutoRefreshEnabled);
        Assert.Equal(15, updated.AutoRefreshMinutes);
        Assert.Equal(updated, new LocalSettingsStore(production.Settings).Load().Settings);
        Assert.Equal(SettingsLoadState.Missing, new LocalSettingsStore(diagnostics.Settings).Load().State);
    }

    [Fact]
    public async Task EmptyWalletPublishesLocalStateWithoutHttp()
    {
        using var scratch = new Scratch();
        var transport = new BlockingTransport();
        using var services = new MobileServices(new MobileStorage(scratch.Path), transport);
        var snapshots = new List<PortfolioSnapshot?>();
        LocalSettings? settings = null;

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await services.RunForegroundAsync(value => settings = value, snapshot =>
        {
            snapshots.Add(snapshot);
            cancellation.Cancel();
        }, cancellation.Token);

        Assert.Equal(new LocalSettings(), settings);
        Assert.Empty(Assert.IsType<PortfolioSnapshot>(Assert.Single(snapshots)).Summary.Positions);
        Assert.False(transport.Entered.Task.IsCompleted);
        services.Wallet.ValidateCurrent();
    }

    [Fact]
    public async Task FailedStartupPreservesAnExistingUnreadableWallet()
    {
        using var scratch = new Scratch();
        var storage = new MobileStorage(scratch.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(storage.Wallet)!);
        var unreadable = "unreadable SQLite fixture"u8.ToArray();
        File.WriteAllBytes(storage.Wallet, unreadable);
        using var services = new MobileServices(storage, new BlockingTransport());
        var snapshots = new List<PortfolioSnapshot?>();

        await services.RunForegroundAsync(_ => { }, snapshots.Add, TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(snapshots));
        Assert.Equal(unreadable, File.ReadAllBytes(storage.Wallet));
    }

    [Fact]
    public async Task CancellationDuringHttpSuppressesPublicationAfterTheLocalSnapshot()
    {
        using var scratch = new Scratch();
        var transport = new BlockingTransport();
        using var services = new MobileServices(new MobileStorage(scratch.Path), transport);
        services.Wallet.InitializeNew();
        Assert.True(services.Coins.InsertCoin(new Coin(0, "BTC", 1m, 10m, 0m)));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var snapshots = new List<PortfolioSnapshot?>();
        var run = services.RunForegroundAsync(_ => { }, snapshots.Add, cancellation.Token);
        try
        {
            await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation.Token);
            Assert.IsType<PortfolioSnapshot>(Assert.Single(snapshots));
        }
        finally
        {
            await cancellation.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Assert.True(transport.Cancelled);
        Assert.Single(snapshots);
    }

    [Fact]
    public async Task ResumeWaitsForThePrecedingCycleAndDestroyCancelsTheReplacement()
    {
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacement = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        await using var cycle = new ForegroundCycle(async token =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.SetResult(token);
                await finish.Task;
            }
            else
            {
                replacement.SetResult(token);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
        });

        cycle.Start();
        try
        {
            var firstToken = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            cycle.Start();
            Assert.Equal(1, Volatile.Read(ref calls));
            cycle.Stop();
            cycle.Start();
            Assert.True(firstToken.IsCancellationRequested);
            Assert.False(replacement.Task.IsCompleted);
        }
        finally
        {
            finish.TrySetResult();
        }

        var nextToken = await replacement.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(nextToken.IsCancellationRequested);
        await cycle.DisposeAsync();
        Assert.True(nextToken.IsCancellationRequested);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void NavigationUsesDistinctRoutesAndLocalizedLabelsWithoutChangingUsdPrecision()
    {
        var english = MobileText.Culture(LocalSettings.EnglishLanguage);
        var portuguese = MobileText.Culture(LocalSettings.BrazilianPortugueseLanguage);
        Assert.Equal("portfolio", Destinations.Initial.Route);
        Assert.Equal(5, Destinations.All.Select(destination => destination.Route).Distinct().Count());
        Assert.Equal(new[] { "Portfolio", "Simulators", "Goals", "History", "Settings" },
            Destinations.All.Select(destination => MobileText.Get(destination.Key, english)));
        Assert.Equal(new[] { "Carteira", "Simuladores", "Metas", "Histórico", "Configurações" },
            Destinations.All.Select(destination => MobileText.Get(destination.Key, portuguese)));
        Assert.Equal("USD 0.1234567890123456789012345678", MobileText.FormatUsd(0.1234567890123456789012345678m, english));
        Assert.Equal("USD 0,1234567890123456789012345678", MobileText.FormatUsd(0.1234567890123456789012345678m, portuguese));
    }

    private sealed class Scratch : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("CIM-MobileFoundation-");
        public string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class BlockingTransport : HttpMessageHandler
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelled { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Entered.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException)
            {
                Cancelled = true;
                throw;
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
