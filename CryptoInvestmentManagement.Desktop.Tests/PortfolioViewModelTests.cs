using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Threading.Channels;
using CryptoInvestmentManagement.Desktop.Converters;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Desktop.ViewModels;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.Diagnostics;
using CryptoInvestmentManagement.Services.MarketData;
using Xunit;

namespace CryptoInvestmentManagement.Desktop.Tests;

public sealed class PortfolioViewModelTests
{
    [Fact]
    public async Task InitialLoadPublishesCachedValuesWhileNetworkWaitsAndDisposalCancelsTheOnlyRequest()
    {
        using var root = new TemporaryFolder();
        var transport = new BlockingTransport();
        using var services = new DesktopServices(root.Path, transport);
        services.Wallet.InitializeNew();
        services.Coins.InsertCoin(Position("BTC", 2m, 100m, 150m));
        SaveQuotes(services);
        var localization = new LocalizationSource();
        using var viewModel = new PortfolioViewModel(services, localization, new Dialogs());

        await viewModel.InitializeAsync(new LocalSettings(AutoRefreshEnabled: false));
        await WaitForAsync(transport.Entered.Task);

        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.IsRefreshing);
        Assert.Equal(100m, viewModel.TotalInvested);
        Assert.Equal(120m, viewModel.PortfolioValue);
        Assert.Equal(20m, viewModel.TotalProfit);
        Assert.Equal(20m, viewModel.TotalReturn);
        Assert.Contains(localization["PortfolioMarketRefreshing"], viewModel.StatusText, StringComparison.Ordinal);
        var row = Assert.Single(viewModel.Rows);
        Assert.Equal(QuoteAvailability.Cached, row.QuoteAvailability);
        Assert.Equal(150m, row.TargetProfitPrice);
        Assert.NotNull(row.QuoteTime);

        var english = row.QuoteTooltip;
        localization.SetLanguage(LocalSettings.BrazilianPortugueseLanguage);
        Assert.NotEqual(english, row.QuoteTooltip);
        Assert.Contains(localization["PortfolioQuoteCached"], row.QuoteText, StringComparison.Ordinal);

        Assert.False(viewModel.RefreshCommand.CanExecute(null));
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(1, transport.Requests);
        viewModel.Dispose();
        await WaitForAsync(transport.Cancelled.Task);
    }

    [Fact]
    public async Task OfflineMutationsPreserveIndividualRowsAndConsolidateOnlyValuedResolvedAssets()
    {
        using var root = new TemporaryFolder();
        var transport = new OfflineTransport();
        using var services = new DesktopServices(root.Path, transport);
        services.Wallet.InitializeNew();
        SaveQuotes(services);
        var dialogs = new Dialogs();
        using var viewModel = new PortfolioViewModel(services, new LocalizationSource(), dialogs);
        await viewModel.InitializeAsync(new LocalSettings(AutoRefreshEnabled: false));
        Assert.True(viewModel.IsEmpty);
        Assert.False(viewModel.HasDistribution);
        Assert.False(viewModel.EditPositionCommand.CanExecute(null));

        dialogs.Edit = (existing, cache) =>
        {
            Assert.Null(existing);
            Assert.Equal(60m, cache(" BTC ").Price?.Price);
            Assert.Equal(80m, cache("ETH").Price?.Price);
            Assert.Equal(QuoteAvailability.Cached, cache("BTC").Availability);
            Assert.Equal(QuoteAvailability.Unavailable, cache("UNKNOWN").Availability);
            return Position("BTC", 10m, 300m);
        };
        await viewModel.AddPositionCommand.ExecuteAsync(null);
        await AddAsync(viewModel, dialogs, Position("btc", 2m, 80m));
        await AddAsync(viewModel, dialogs, Position("ETH", 3m, 100m));
        Assert.Equal(480m, viewModel.TotalInvested);
        Assert.Equal(960m, viewModel.PortfolioValue);
        Assert.Equal(480m, viewModel.TotalProfit);
        Assert.Equal(100m, viewModel.TotalReturn);
        Assert.Equal(new[] { 2m, 3m, 10m }, viewModel.Rows.OrderBy(row => row.Quantity).Select(row => row.Quantity));
        Assert.Collection(viewModel.Distribution,
            btc => Assert.Equal(("BTC", 720m, 75m), (btc.Name, btc.Value, btc.Percent!.Value)),
            eth => Assert.Equal(("ETH", 240m, 25m), (eth.Name, eth.Value, eth.Percent!.Value)));
        var colors = viewModel.Distribution.ToDictionary(row => row.Name, row => row.ColorIndex);

        var ethRow = Assert.Single(viewModel.Rows, row => row.Symbol == "ETH");
        viewModel.SelectedPosition = ethRow;
        dialogs.Edit = (existing, cache) =>
        {
            Assert.Equal(ethRow.Id, existing!.Id);
            Assert.Equal(80m, cache("eth").Price?.Price);
            return Position("ETH", 12m, 100m, 500m);
        };
        await viewModel.EditPositionCommand.ExecuteAsync(null);
        Assert.Equal(ethRow.Id, viewModel.SelectedPosition?.Id);
        Assert.Equal(12m, viewModel.SelectedPosition?.Quantity);
        Assert.Equal(500m, viewModel.SelectedPosition?.TargetProfitPrice);
        Assert.Equal("ETH", viewModel.Distribution[0].Name);
        Assert.All(viewModel.Distribution, slice => Assert.Equal(colors[slice.Name], slice.ColorIndex));

        await AddAsync(viewModel, dialogs, Position("UNKNOWN", 1m, 40m));
        Assert.True(viewModel.IsPartial);
        Assert.Equal(1680m, viewModel.PortfolioValue);
        Assert.Equal(1200m, viewModel.TotalProfit);
        Assert.Equal(250m, viewModel.TotalReturn);
        Assert.NotEmpty(viewModel.FinancialCoverage);
        Assert.Equal(1680m, viewModel.DistributionTotal);
        Assert.Equal(2, viewModel.Distribution.Count);
        var unpriced = Assert.Single(viewModel.Rows, row => row.Symbol == "UNKNOWN");
        Assert.Null(unpriced.CurrentValue);
        Assert.Null(unpriced.AssetWeightPercentage);
        Assert.Equal(QuoteAvailability.Unavailable, unpriced.QuoteAvailability);
        Assert.Equal(0, transport.Requests);
    }

    [Fact]
    public async Task DeleteCancellationAndConcurrentEditKeepThePositionAndAuthorizedDeleteKeepsIndependentGoal()
    {
        using var root = new TemporaryFolder();
        var transport = new OfflineTransport();
        using var services = new DesktopServices(root.Path, transport);
        services.Wallet.InitializeNew();
        var localization = new LocalizationSource();
        var dialogs = new Dialogs();
        using var viewModel = new PortfolioViewModel(services, localization, dialogs);
        await viewModel.InitializeAsync(new LocalSettings(AutoRefreshEnabled: false));
        await AddAsync(viewModel, dialogs, Position("BTC", 2m, 100m, 150m));
        viewModel.SelectedPosition = Assert.Single(viewModel.Rows);
        var id = viewModel.SelectedPosition.Id;
        var goal = services.Goals.Create(new GoalDraft(GoalType.PositionReturn, 20m, PositionId: id));

        dialogs.Confirm = _ => false;
        await viewModel.DeletePositionCommand.ExecuteAsync(null);
        Assert.NotNull(services.Coins.GetCoinById(id));
        Assert.False(viewModel.HasOperationNotice);

        dialogs.Confirm = current =>
        {
            Assert.Equal(id, current.Id);
            Assert.True(services.Coins.UpdateCoin(id, Position("BTC", 3m, 100m, 150m)));
            return true;
        };
        await viewModel.DeletePositionCommand.ExecuteAsync(null);
        Assert.Equal(3m, services.Coins.GetCoinById(id)?.Quantity);
        Assert.Equal(3m, viewModel.SelectedPosition?.Quantity);
        Assert.True(viewModel.IsOperationError);
        Assert.Equal(localization.Describe(OperationError.StaleSnapshot), viewModel.OperationNotice);

        dialogs.Confirm = _ => true;
        await viewModel.DeletePositionCommand.ExecuteAsync(null);
        Assert.Null(services.Coins.GetCoinById(id));
        Assert.Null(viewModel.SelectedPosition);
        Assert.True(viewModel.IsEmpty);
        var keptGoals = services.Goals.GetAll();
        Assert.Equal(goal.Id, Assert.Single(keptGoals, candidate => !candidate.IsLegacy).Id);
        Assert.Equal(id, Assert.Single(keptGoals, candidate => candidate.IsLegacy).Definition.PositionId);
        Assert.Equal(localization["PortfolioPositionDeleted"], viewModel.OperationNotice);
        Assert.Equal(0, transport.Requests);
    }

    [Fact]
    public async Task ExportHonorsCancellationAndOverwriteAndWritesTheOfflineAssessmentToCsvAndXlsx()
    {
        using var root = new TemporaryFolder();
        var transport = new OfflineTransport();
        using var services = new DesktopServices(root.Path, transport);
        services.Wallet.InitializeNew();
        SaveQuotes(services);
        var localization = new LocalizationSource();
        var dialogs = new Dialogs();
        using var viewModel = new PortfolioViewModel(services, localization, dialogs);
        await viewModel.InitializeAsync(new LocalSettings(AutoRefreshEnabled: false));
        await AddAsync(viewModel, dialogs, Position("BTC", 2m, 100m));
        var csv = Path.Combine(root.Path, "assessment.csv");
        var xlsx = Path.Combine(root.Path, "assessment.xlsx");

        await viewModel.ExportCommand.ExecuteAsync(null);
        Assert.False(File.Exists(csv));
        Assert.False(viewModel.HasOperationNotice);

        File.WriteAllText(csv, "original");
        dialogs.Destination = new ExportDestination(csv, Overwrite: false);
        await viewModel.ExportCommand.ExecuteAsync(null);
        Assert.Equal("original", File.ReadAllText(csv));
        Assert.Equal(localization.Describe(OperationError.DestinationExists), viewModel.OperationNotice);

        dialogs.Destination = new ExportDestination(csv, Overwrite: true);
        await viewModel.ExportCommand.ExecuteAsync(null);
        Assert.Contains("\"BTC\"", File.ReadAllText(csv), StringComparison.Ordinal);
        Assert.Equal(localization["PortfolioExported"], viewModel.OperationNotice);

        dialogs.Destination = new ExportDestination(xlsx, Overwrite: false);
        await viewModel.ExportCommand.ExecuteAsync(null);
        using var archive = ZipFile.OpenRead(xlsx);
        Assert.NotNull(archive.GetEntry("[Content_Types].xml"));
        Assert.Equal(120m, viewModel.PortfolioValue);
        Assert.Equal(0, transport.Requests);
    }

    [Fact]
    public async Task FailedRefreshIdentifiesStaleCacheAndKeepsPreviouslyAvailableValues()
    {
        using var root = new TemporaryFolder();
        using var services = new DesktopServices(root.Path, new ScriptedTransport(_ => new(HttpStatusCode.BadRequest)));
        services.Wallet.InitializeNew();
        services.Coins.InsertCoin(Position("BTC", 2m, 100m));
        services.Coins.InsertCoin(Position("UNKNOWN", 1m, 40m));
        var earlier = DateTimeOffset.UtcNow.AddDays(-1);
        services.Cache.Save([new MarketPrice("BTC", "BTCUSD", 60m, earlier, earlier)]);
        var localization = new LocalizationSource();
        using var viewModel = new PortfolioViewModel(services, localization, new Dialogs());
        var refreshed = ObserveRefreshCompletion(viewModel);

        await viewModel.InitializeAsync(new LocalSettings(AutoRefreshEnabled: false));
        await WaitForAsync(refreshed);

        Assert.True(viewModel.IsStale);
        Assert.True(viewModel.IsPartial);
        Assert.Equal(120m, viewModel.DistributionTotal);
        Assert.Equal(120m, viewModel.PortfolioValue);
        Assert.Contains(localization["PortfolioMarketFailed"], viewModel.StatusText, StringComparison.Ordinal);
        Assert.Contains(localization["PortfolioMarketCached"], viewModel.StatusText, StringComparison.Ordinal);
        Assert.Contains(localization["PortfolioMarketStale"], viewModel.StatusText, StringComparison.Ordinal);
        Assert.DoesNotContain(localization["PortfolioMarketFresh"], viewModel.StatusText, StringComparison.Ordinal);
        Assert.Equal(earlier, Assert.Single(viewModel.Rows, row => row.Symbol == "BTC").QuoteTime);
    }

    [Fact]
    public async Task MarketAmbiguityKeepsValuedRowsSeparateEvenWithTheSamePreviouslyCachedPrice()
    {
        using var root = new TemporaryFolder();
        const string catalog = """
            {"symbols":[{"symbol":"BTCUSD","baseAsset":"BTC","quoteAsset":"USD","status":"TRADING","isSpotTradingAllowed":true},
            {"symbol":"BTCOTHERUSD","baseAsset":"BTC","quoteAsset":"USD","status":"TRADING","isSpotTradingAllowed":true}]}
            """;
        var transport = new ScriptedTransport(uri => Json(uri.AbsolutePath == "/api/v3/exchangeInfo"
            ? catalog : """[{"symbol":"BTCUSD","price":"60"}]"""));
        using var services = new DesktopServices(root.Path, transport);
        services.Wallet.InitializeNew();
        services.Coins.InsertCoin(Position("BTC", 2m, 100m));
        services.Coins.InsertCoin(Position("BTC", 1m, 40m));
        SaveQuotes(services);
        var localization = new LocalizationSource();
        using var viewModel = new PortfolioViewModel(services, localization, new Dialogs());
        var refreshed = ObserveRefreshCompletion(viewModel);

        await viewModel.InitializeAsync(new LocalSettings(AutoRefreshEnabled: false));
        await WaitForAsync(refreshed);

        Assert.Equal(2, viewModel.Rows.Count);
        Assert.Equal(new[] { 120m, 60m }, viewModel.Distribution.Select(slice => slice.Value));
        Assert.Equal(2, viewModel.Distribution.Select(slice => slice.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(viewModel.Rows, row => Assert.Contains(localization["PortfolioQuoteAmbiguous"], row.QuoteText, StringComparison.Ordinal));
    }

    [Fact]
    public async Task OneAutomaticCycleReschedulesAtFiveFifteenAndThirtyAndCanBeDisabledWithoutDisablingManualRefresh()
    {
        using var root = new TemporaryFolder();
        const string catalog = """
            {"symbols":[{"symbol":"BTCUSD","baseAsset":"BTC","quoteAsset":"USD","status":"TRADING","isSpotTradingAllowed":true}]}
            """;
        var tickerRequests = 0;
        var transport = new ScriptedTransport(uri =>
        {
            if (uri.AbsolutePath == "/api/v3/exchangeInfo")
                return Json(catalog);
            Interlocked.Increment(ref tickerRequests);
            return Json("""[{"symbol":"BTCUSD","price":"60"}]""");
        });
        using var services = new DesktopServices(root.Path, transport);
        services.Wallet.InitializeNew();
        services.Coins.InsertCoin(Position("BTC", 2m, 100m));
        var clock = new MaintenanceClock();
        using var viewModel = new PortfolioViewModel(services, new LocalizationSource(), new Dialogs(), clock);

        await viewModel.InitializeAsync(new LocalSettings());
        var scheduled = await clock.WaitForTickAsync();
        Assert.Equal(1, Volatile.Read(ref tickerRequests));
        foreach (var minutes in LocalSettings.RefreshIntervals)
        {
            if (minutes != 5)
            {
                viewModel.UsePreferences(new LocalSettings(AutoRefreshMinutes: minutes));
                scheduled = await clock.WaitForTickAsync();
            }

            var previousRequests = Volatile.Read(ref tickerRequests);
            clock.Advance(scheduled, minutes - 1);
            scheduled = await clock.WaitForTickAsync();
            Assert.Equal(previousRequests, Volatile.Read(ref tickerRequests));
            clock.Advance(scheduled, 1);
            scheduled = await clock.WaitForTickAsync();
            Assert.Equal(previousRequests + 1, Volatile.Read(ref tickerRequests));
        }

        viewModel.UsePreferences(new LocalSettings(AutoRefreshEnabled: false));
        scheduled = await clock.WaitForTickAsync();
        clock.Advance(scheduled, 30);
        await clock.WaitForTickAsync();
        Assert.Equal(4, Volatile.Read(ref tickerRequests));
        Assert.True(viewModel.RefreshCommand.CanExecute(null));
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(5, Volatile.Read(ref tickerRequests));
    }

    [Fact]
    public async Task AllocationUsesDifferentColorsForAssetsThatPreviouslySharedAColor()
    {
        using var root = new TemporaryFolder();
        using var services = new DesktopServices(root.Path, new OfflineTransport());
        services.Wallet.InitializeNew();
        string[] symbols = ["PENDLE", "LINK", "DOGE", "BTC", "SYNTHETICPORTFOLIOTOKEN"];
        var now = DateTimeOffset.UtcNow;
        services.Cache.Save(symbols.Select(symbol => new MarketPrice(symbol, symbol + "USD", 1m, now, now)).ToArray());
        foreach (var symbol in symbols)
            services.Coins.InsertCoin(Position(symbol, 1m, 1m));
        services.Coins.InsertCoin(Position("BTC", 90m, 80m));
        using var viewModel = new PortfolioViewModel(services, new LocalizationSource(), new Dialogs());

        await viewModel.InitializeAsync(new LocalSettings(AutoRefreshEnabled: false));

        Assert.Equal(symbols.Length, viewModel.Distribution.Count);
        Assert.Equal(symbols.Length, viewModel.Distribution.Select(slice => AllocationColorConverter.GetColor(slice.ColorIndex)).Distinct().Count());
        Assert.Equal("BTC", viewModel.Distribution[0].Name);
        Assert.Equal(91m, viewModel.Distribution[0].Value);
    }

    private static Coin Position(string symbol, decimal quantity, decimal invested, decimal target = 0m) =>
        new(0, symbol, quantity, invested, target);

    private static Task AddAsync(PortfolioViewModel viewModel, Dialogs dialogs, Coin position)
    {
        dialogs.Edit = (_, _) => position;
        return viewModel.AddPositionCommand.ExecuteAsync(null);
    }

    private static void SaveQuotes(DesktopServices services)
    {
        var now = DateTimeOffset.UtcNow;
        services.Cache.Save([new MarketPrice("BTC", "BTCUSD", 60m, now, now),
            new MarketPrice("ETH", "ETHUSD", 80m, now, now)]);
    }

    private static Task WaitForAsync(Task task) => task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    private static Task ObserveRefreshCompletion(PortfolioViewModel viewModel)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(PortfolioViewModel.IsRefreshing) && !viewModel.IsRefreshing)
                completed.TrySetResult();
        };
        return completed.Task;
    }

    private static HttpResponseMessage Json(string payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json")
    };

    private sealed class ScriptedTransport(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request.RequestUri!));
    }

    private sealed class MaintenanceClock : TimeProvider
    {
        private long _ticks = DateTimeOffset.UtcNow.UtcTicks;
        private readonly Channel<Tick> _scheduled = Channel.CreateUnbounded<Tick>();

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var tick = new Tick(callback, state);
            _scheduled.Writer.TryWrite(tick);
            return tick;
        }

        public Task<Tick> WaitForTickAsync() => _scheduled.Reader.ReadAsync(TestContext.Current.CancellationToken)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        public void Advance(Tick tick, int minutes)
        {
            Interlocked.Add(ref _ticks, TimeSpan.FromMinutes(minutes).Ticks);
            tick.Fire();
        }

        public sealed class Tick(TimerCallback callback, object? state) : ITimer
        {
            private int _disposed;

            public void Fire()
            {
                if (Volatile.Read(ref _disposed) == 0)
                    callback(state);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

            public void Dispose() => Volatile.Write(ref _disposed, 1);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class Dialogs : IPortfolioDialogs
    {
        public Func<Coin?, Func<string?, QuoteStatus>, Coin?> Edit { get; set; } = (_, _) => null;
        public Func<Coin, bool> Confirm { get; set; } = _ => false;
        public ExportDestination? Destination { get; set; }

        public Coin? EditPosition(Coin? existing, Func<string?, QuoteStatus> quoteForSymbol) => Edit(existing, quoteForSymbol);
        public bool ConfirmDelete(Coin position) => Confirm(position);
        public ExportDestination? ChooseExportDestination() => Destination;
    }

    private sealed class OfflineTransport : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    private sealed class BlockingTransport : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException("The blocking test transport expected cancellation.");
            }
            finally
            {
                Cancelled.TrySetResult();
            }
        }
    }
}
