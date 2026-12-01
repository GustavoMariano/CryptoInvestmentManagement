using System.Net;
using System.Threading.Channels;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Mobile.Resources.Localization;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;
using Xunit;

namespace CryptoInvestmentManagement.Tests.MobilePortfolio;

public sealed class MobilePortfolioTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0, "2.5", "25", "", "10")]
    [InlineData(1, "2.5", "", "10", "25")]
    [InlineData(2, "", "25", "10", "2.5")]
    public void EntryModesUseSharedAmounts(int mode, string quantity, string invested, string average, string calculated)
    {
        var culture = MobileText.Culture("en-US");
        var draft = PositionDraft.Read((PositionEntryMode)mode, " btc ", quantity, invested, average, "30",
            null, null, culture, submitted: true);
        var coin = Assert.IsType<Coin>(draft.Coin);
        Assert.Equal("BTC", coin.Symbol);
        Assert.Equal(2.5m, coin.Quantity);
        Assert.Equal(25m, coin.AmountInvested);
        Assert.Equal(30m, coin.TargetProfitPrice);
        Assert.Equal(calculated, DecimalInput.Format(draft.Calculated!.Value, culture));
    }

    [Fact]
    public void PortugueseDraftPreservesExactPrecisionAndReportsInvalidFields()
    {
        var culture = MobileText.Culture("pt-BR");
        var draft = PositionDraft.Read(PositionEntryMode.CalculateAverage, "X".PadLeft(128, 'A'),
            "0,1234567890123456789012345678", "12,50", "", "", null, null, culture, submitted: true);
        Assert.Equal(0.1234567890123456789012345678m, Assert.IsType<Coin>(draft.Coin).Quantity);

        var invalid = PositionDraft.Read(PositionEntryMode.CalculateAverage, "TWO WORDS", "0", "1,00000000000000000000000000001",
            "", "-1", null, null, culture, submitted: true);
        Assert.Null(invalid.Coin);
        Assert.Equal("FieldSymbol", invalid.SymbolError);
        Assert.Equal("FieldPositive", invalid.QuantityError);
        Assert.Equal("FieldNumber", invalid.InvestedError);
        Assert.Equal("FieldNonnegative", invalid.TargetError);
        Assert.Equal("Informe um valor maior que zero.", MobileText.Get(invalid.QuantityError!, culture));
    }

    [Fact]
    public void SwitchingModeDoesNotRoundPersistedCapitalOrLegacyTarget()
    {
        var culture = MobileText.Culture("en-US");
        var original = new Coin(42, "btc", 3m, 1m, -5m);
        var first = PositionDraft.Read(PositionEntryMode.CalculateAverage, "btc", "3", "1", "", "-5",
            original, null, culture, submitted: true);
        var draft = PositionDraft.Read(PositionEntryMode.CalculateInvested, "btc", "3", "",
            DecimalInput.Format(first.Calculated!.Value, culture), "-5", original, first.Amounts, culture, submitted: true);
        var result = Assert.IsType<Coin>(draft.Coin);
        Assert.Equal(42, result.Id);
        Assert.Equal("btc", result.Symbol);
        Assert.Equal(1m, result.AmountInvested);
        Assert.Equal(-5m, result.TargetProfitPrice);
    }

    [Fact]
    public async Task WalletWritesPublishCommittedRowsAndKeepLinkedGoalHistory()
    {
        await using var fixture = new WalletFixture(new OfflineTransport(), history: true);
        fixture.Quote("BTC", 25m);
        fixture.Start();
        var empty = await fixture.ReadAsync();
        Assert.Equal(PortfolioCoverage.Empty, PortfolioPresentation.Coverage(empty.Summary));

        var original = new Coin(0, "BTC", 0.1234567890123456789012345678m, 2m, 0m);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.SavePositionAsync(original, empty));
        var first = await fixture.ReadAsync();
        var goal = fixture.Services.Goals.Create(new GoalDraft(GoalType.PositionValue, 50m, PositionId: original.Id));
        Assert.NotNull(fixture.Services.History.GetLatest());

        var duplicate = new Coin(0, "BTC", 2m, 30m, 0m);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.SavePositionAsync(duplicate, first));
        var second = await fixture.ReadAsync();
        Assert.Equal(2, second.Summary.Positions.Count);
        Assert.NotEqual(original.Id, duplicate.Id);
        Assert.Equal(PortfolioCoverage.Full, PortfolioPresentation.Coverage(second.Summary));
        Assert.Equal(original.Quantity, PortfolioPresentation.Find(second, original.Id)!.Quantity);
        Assert.Equal(duplicate.Quantity, PortfolioPresentation.Find(second, duplicate.Id)!.Quantity);

        var edit = new Coin(original.Id, "BTC", original.Quantity, 3m, 0m);
        Assert.Equal(PositionWriteResult.Conflict, await fixture.Services.SavePositionAsync(edit, first));
        var current = await fixture.ReadAsync();
        Assert.Equal(2m, PortfolioPresentation.Find(current, original.Id)!.AmountInvested);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.SavePositionAsync(edit, current));
        var edited = await fixture.ReadAsync();
        Assert.Equal(3m, PortfolioPresentation.Find(edited, original.Id)!.AmountInvested);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.DeletePositionAsync(original.Id, edited));
        var deleted = await fixture.ReadAsync();
        Assert.Null(PortfolioPresentation.Find(deleted, original.Id));
        Assert.Equal(duplicate.Id, Assert.Single(deleted.Summary.Positions).Id);
        Assert.Equal(goal.Id, fixture.Services.Goals.Get(goal.Id)!.Id);
        Assert.NotNull(fixture.Services.History.GetLatest());
    }

    [Fact]
    public async Task AllocationUsesValuedSubtotalAndKeepsColorWhenValueOrderChanges()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        var longSymbol = new string('L', 92);
        fixture.Insert("BTC", 1m, 5m);
        fixture.Insert("btc", 2m, 15m);
        fixture.Insert("ETH", 1m, 10m);
        fixture.Insert(longSymbol, 1m, 4m);
        fixture.Insert("UNQUOTED", 1m, 4m);
        fixture.Quote("BTC", 10m);
        fixture.Quote("ETH", 20m);
        fixture.Quote(longSymbol, 50m);
        var snapshot = fixture.Services.Portfolio.Load();
        Assert.Equal(PortfolioCoverage.Partial, PortfolioPresentation.Coverage(snapshot.Summary));
        Assert.Null(snapshot.Summary.CurrentValue);
        Assert.Equal(100m, snapshot.Summary.ValuedSubtotal);
        Assert.Null(snapshot.Summary.TotalProfit);
        var allocation = PortfolioPresentation.Allocation(snapshot);
        var btc = Assert.Single(allocation, row => row.Slice.Symbol == "BTC");
        Assert.Equal(30m, btc.Slice.Value);
        Assert.Equal(30m, btc.Slice.Percentage);
        Assert.Equal(longSymbol, allocation[0].Slice.Symbol);
        Assert.Equal(3, allocation.Select(row => row.Color).Distinct().Count());
        Assert.Equal(12, PortfolioPresentation.AllocationColors.Distinct().Count());
        fixture.Quote("BTC", 50m, seconds: 1);
        var later = PortfolioPresentation.Allocation(fixture.Services.Portfolio.Load());
        Assert.Equal("BTC", later[0].Slice.Symbol);
        Assert.Equal(btc.Color, later[0].Color);
    }

    [Fact]
    public async Task NumericSortingUsesExactDecimalsAndRetainsIndividualIdsAndMissingValues()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        fixture.Insert("BTC", 0.19m, 41m);
        fixture.Insert("ETH", 1.1m, 10m);
        fixture.Insert("BTC", 0.2m, 20m);
        var snapshot = fixture.Services.Portfolio.Load();
        var culture = MobileText.Culture("pt-BR");
        Assert.Equal(PortfolioCoverage.Unavailable, PortfolioPresentation.Coverage(snapshot.Summary));
        Assert.Empty(PortfolioPresentation.Allocation(snapshot));
        Assert.Equal("—", PortfolioPresentation.Money(snapshot.Summary.CurrentValue, culture));
        var sorted = PortfolioPresentation.Sort(snapshot.Summary.Positions, PositionSort.Quantity, false, culture).ToArray();
        Assert.Equal(new[] { 0.19m, 0.2m, 1.1m }, sorted.Select(position => position.Quantity));
        Assert.NotEqual(sorted[0].Id, sorted[1].Id);
        Assert.Equal(new[] { "BTC", "BTC", "ETH" },
            PortfolioPresentation.Sort(sorted, PositionSort.Symbol, false, culture).Select(position => position.Symbol));

        fixture.Quote("BTC", 100m);
        var partial = fixture.Services.Portfolio.Load();
        var byValue = PortfolioPresentation.Sort(partial.Summary.Positions, PositionSort.CurrentValue, true, culture).ToArray();
        Assert.Equal(new decimal?[] { 20m, 19m, null }, byValue.Select(position => position.CurrentValue));
        Assert.Equal("<0,01%", PortfolioPresentation.Percent(0.0001m, culture));
    }

    [Fact]
    public async Task OfflineRefreshRetainsTheCachedAmountsAndTimestamp()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        fixture.Insert("BTC", 2m, 10m);
        fixture.Quote("BTC", 25m, seconds: -6000);
        fixture.Start();
        var before = await fixture.ReadAsync();
        Assert.Equal(50m, before.Summary.CurrentValue);
        Assert.True(before.HasStalePrices);

        Assert.True(await fixture.Services.RefreshAsync());
        var offline = await fixture.ReadAsync();
        Assert.True(PortfolioPresentation.IsOffline(offline.Market));
        Assert.True(offline.HasStalePrices);
        Assert.Equal(before.Summary.CurrentValue, offline.Summary.CurrentValue);
        Assert.Equal(PortfolioPresentation.LatestQuote(before), PortfolioPresentation.LatestQuote(offline));
        Assert.Equal(QuoteAvailability.Stale, offline.Market.ForSymbol("BTC").Availability);
    }

    [Fact]
    public async Task ConcurrentRefreshAndWritesDoNotPublishAnObsoleteSnapshot()
    {
        var transport = new BlockingTransport();
        await using var fixture = new WalletFixture(transport);
        fixture.Insert("BTC", 1m, 10m);
        fixture.Start();
        var baseline = await fixture.ReadAsync();
        var pending = fixture.Services.RefreshAsync();
        await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8), TestToken);
        Assert.True(await fixture.Services.RefreshAsync());
        Assert.Equal(1, transport.Calls);

        var next = new Coin(0, "ETH", 2m, 20m, 0m);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.SavePositionAsync(next, baseline));
        var changed = await fixture.ReadAsync();
        Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(8), TestToken));
        Assert.True(transport.Cancelled);
        Assert.Equal(2, changed.Summary.Positions.Count);
        Assert.False(fixture.HasQueuedSnapshot);
        Assert.True(fixture.Services.Portfolio.IsCurrent(changed));
    }

    private sealed class WalletFixture : IAsyncDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("CIM-MobilePortfolio-");
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        private readonly Channel<PortfolioSnapshot> _snapshots = Channel.CreateUnbounded<PortfolioSnapshot>();
        private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
        private Task? _foreground;
        public MobileServices Services { get; }
        public bool HasQueuedSnapshot => _snapshots.Reader.TryPeek(out _);

        public WalletFixture(HttpMessageHandler transport, bool history = false)
        {
            SQLitePCL.Batteries_V2.Init();
            Services = new MobileServices(new MobileStorage(_directory.FullName), transport);
            Services.Wallet.InitializeNew();
            Services.Settings.Save(new LocalSettings(AutoRefreshEnabled: false, PortfolioHistoryEnabled: history));
        }

        public void Insert(string symbol, decimal quantity, decimal invested) =>
            Services.Coins.InsertCoin(new Coin(0, symbol, quantity, invested, 0m));

        public void Quote(string symbol, decimal price, int seconds = 0)
        {
            var time = _now.AddSeconds(seconds);
            Services.Quotes.Save([new MarketPrice(symbol, symbol + "USD", price, time, time)]);
        }

        public void Start() => _foreground = Services.RunForegroundAsync(_ => { }, snapshot =>
        {
            if (snapshot is { } valid)
                _snapshots.Writer.TryWrite(valid);
        }, _stop.Token);

        public Task<PortfolioSnapshot> ReadAsync() =>
            _snapshots.Reader.ReadAsync(TestToken).AsTask().WaitAsync(TimeSpan.FromSeconds(8), TestToken);

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            if (_foreground is not null)
                await _foreground;
            _stop.Dispose();
            Services.Dispose();
            _directory.Delete(recursive: true);
        }
    }

    private sealed class OfflineTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.NameResolutionError, "Synthetic DNS failure"));
    }

    private sealed class BlockingTransport : HttpMessageHandler
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public bool Cancelled { get; private set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref _calls);
            Entered.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
