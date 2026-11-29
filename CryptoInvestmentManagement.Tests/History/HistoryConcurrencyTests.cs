using CryptoInvestmentManagement.Domain.History;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Services.History;
using CryptoInvestmentManagement.Services.Portfolio;
using CryptoInvestmentManagement.Tests.Storage;
using Microsoft.Data.Sqlite;
using Xunit;
using static CryptoInvestmentManagement.Tests.MarketData.MarketTestContext;

namespace CryptoInvestmentManagement.Tests.History;

public sealed class HistoryConcurrencyTests
{
    [Fact]
    public async Task DisablingHistoryDuringPreparationPreventsThePendingWrite()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        fixture.Insert("BTC", 1m, 9m);
        fixture.Cache("BTC", 12m);
        var token = TestContext.Current.CancellationToken;
        using var clock = new BlockingHistoryZone(fixture.Clock.GetUtcNow(), token);
        var history = new PortfolioHistoryService(fixture.Store, fixture.Settings, clock);
        var pending = Task.Run(() => fixture.Portfolio(history: history).Load(), token);
        try
        {
            await clock.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
            fixture.Toggle(false);
        }
        finally
        {
            clock.Release.Set();
        }
        Assert.Equal(HistoryWriteState.Disabled, (await pending).HistoryRecording!.State);
        Assert.Empty(history.GetSeries());
    }

    private sealed class BlockingHistoryZone(DateTimeOffset now, CancellationToken token) : TimeProvider, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone
        {
            get
            {
                Entered.TrySetResult();
                Release.Wait(token);
                return TimeZoneInfo.Utc;
            }
        }

        public void Dispose() => Release.Dispose();
    }

    [Theory]
    [InlineData(false, HistoryWriteState.Superseded)]
    [InlineData(true, HistoryWriteState.WalletChanged)]
    public async Task SlowRefreshCannotOverwriteANewerAssessmentOrUseObsoletePositions(bool editWallet, HistoryWriteState expected)
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        var coin = fixture.Insert("BTC", 1m, 50m);
        fixture.Cache("BTC", 55m);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = TestContext.Current.CancellationToken;
        var market = fixture.Network.Service(async (uri, cancellation) =>
        {
            if (uri.AbsolutePath == CatalogPath)
                return BtcCatalog();
            requested.TrySetResult();
            await release.Task.WaitAsync(cancellation);
            return Tickers(("BTCUSD", "80"));
        }, out var handler);
        var portfolio = fixture.Portfolio(market);
        var first = portfolio.Load();
        var old = portfolio.RefreshAsync(first, token);
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));

        if (editWallet)
        {
            coin.Quantity = 2m;
            coin.AmountInvested = 100m;
            fixture.Wallet.Service.UpdateCoin(coin.Id, coin);
        }
        var newer = portfolio.Load();
        Assert.Equal(HistoryWriteState.Recorded, newer.HistoryRecording!.State);
        var assessment = fixture.History.GetLatest()!;

        var busy = await portfolio.RefreshAsync(newer, token);
        Assert.Null(busy.HistoryRecording);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        fixture.Network.Clock.Advance(TimeSpan.FromSeconds(1));
        release.SetResult();
        if (expected == HistoryWriteState.WalletChanged)
            await Assert.ThrowsAsync<PortfolioSnapshotOutdatedException>(() => old);
        else
            Assert.Equal(expected, (await old).HistoryRecording!.State);
        Assert.Equal(assessment, fixture.History.GetLatest());
        Assert.Equal(2, handler.Requests.Length);

        fixture.Network.Clock.Advance(TimeSpan.FromSeconds(1));
        var refreshed = await portfolio.RefreshAsync(newer, token);
        Assert.Equal(HistoryWriteState.Recorded, refreshed.HistoryRecording!.State);
        Assert.Equal(editWallet ? 160m : 80m, fixture.History.GetLatest()!.ValueUsd);
        Assert.Equal(HistoryQuoteState.Fresh, Assert.Single(fixture.History.GetDetails(assessment.Id)!.Positions).QuoteState);
    }

    [Fact]
    public async Task CancellingTheRefreshLeavesTheLastPersistedAssessmentUntouched()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        fixture.Insert("BTC", 1m, 9m);
        fixture.Cache("BTC", 12m);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var market = fixture.Network.Service(async (uri, token) =>
        {
            if (uri.AbsolutePath == CatalogPath)
                return BtcCatalog();
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Tickers(("BTCUSD", "100"));
        }, out _);
        var portfolio = fixture.Portfolio(market);
        var initial = portfolio.Load();
        var expected = fixture.History.GetLatest();
        fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        var pending = portfolio.RefreshAsync(initial, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(expected, fixture.History.GetLatest());
    }

    [Fact]
    public async Task CompetingDatabaseWritersKeepTheNewestOrderAndOneSnapshot()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        fixture.Insert("BTC", 1m, 9m);
        fixture.Cache("BTC", 12m);
        fixture.Portfolio().Load();
        var initial = fixture.History.GetDetails(fixture.History.GetLatest()!.Id)!;
        var firstTime = initial.Summary.EvaluatedAtUtc;
        var old = initial with { Summary = initial.Summary with { EvaluatedAtUtc = firstTime.AddMinutes(1) } };
        var newer = initial with { Summary = initial.Summary with { EvaluatedAtUtc = firstTime.AddMinutes(2) } };
        var token = TestContext.Current.CancellationToken;
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Task.Run(async () =>
        {
            await go.Task.WaitAsync(token);
            return fixture.Store.Record(old, old.Summary.EvaluatedAtUtc.UtcTicks, token);
        }, token);
        var second = Task.Run(async () =>
        {
            await go.Task.WaitAsync(token);
            return new HistoryStore(fixture.Wallet.Database).Record(newer, newer.Summary.EvaluatedAtUtc.UtcTicks, token);
        }, token);
        go.SetResult();
        var results = await Task.WhenAll(first, second);
        Assert.Equal(HistoryWriteState.Recorded, results[1]);
        Assert.Contains(results[0], new[] { HistoryWriteState.Recorded, HistoryWriteState.Superseded });
        Assert.Equal(newer.Summary, Assert.Single(fixture.History.GetSeries()));
    }

    [Fact]
    public void FailedDetailInsertRollsBackHeaderAndAllExistingDetails()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        fixture.Insert("BTC", 1m, 10m);
        fixture.Insert("BTC", 2m, 20m);
        fixture.Cache("BTC", 12m);
        fixture.Portfolio().Load();
        var original = fixture.History.GetDetails(fixture.History.GetLatest()!.Id)!;
        var next = original.Summary.EvaluatedAtUtc.AddMinutes(1);
        var broken = new HistorySnapshot(original.Summary with { EvaluatedAtUtc = next },
            [original.Positions[0], original.Positions[1] with { QuoteState = HistoryQuoteState.Unavailable }]);
        Assert.Throws<SqliteException>(() => fixture.Store.Record(broken, next.UtcTicks, TestContext.Current.CancellationToken));

        var persisted = fixture.History.GetDetails(original.Summary.Id)!;
        Assert.Equal(original.Summary, persisted.Summary);
        Assert.Equal(original.Positions.ToArray(), persisted.Positions.ToArray());
        fixture.Wallet.Database.ValidateCurrent();
    }

    [Fact]
    public void StorageFailureIsVisibleWithoutFailingTheValuationOrPartiallyWritingHistory()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        fixture.Insert("BTC", 1m, 9m);
        fixture.Cache("BTC", 12m);
        var portfolio = fixture.Portfolio();

        using (var connection = TemporaryWallet.Open(fixture.Wallet.DatabasePath, SqliteOpenMode.ReadOnly))
        using (var transaction = connection.BeginTransaction(deferred: true))
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT COUNT(*) FROM TB_CRYPTO_COINS";
            Assert.Equal(1L, command.ExecuteScalar());
            var result = portfolio.Load();
            Assert.Equal(12m, result.Summary.CurrentValue);
            Assert.Equal(HistoryWriteState.Failed, result.HistoryRecording!.State);
            Assert.IsType<SqliteException>(result.HistoryRecording.Cause);
        }

        Assert.Null(fixture.History.GetLatest());
        Assert.Contains("HistoryWrite", File.ReadAllText(fixture.Logs.PathFor("cim.log")));
        Assert.Equal(HistoryWriteState.Recorded, portfolio.Load().HistoryRecording!.State);
    }

    [Fact]
    public async Task AnAmbiguousCachedQuoteIsKeptAsObservedButExcludedFromAssetSeries()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        fixture.Insert("BTC", 1m, 4m);
        fixture.Insert("btc", 2m, 8m);
        fixture.Cache("BTC", 8m, "OLDUSD");
        var market = fixture.Network.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(Market("FIRSTUSD", "BTC", "USD"), Market("SECONDUSD", "BTC", "USD"))
            : Tickers(("FIRSTUSD", "10"), ("SECONDUSD", "20")), out _);
        var portfolio = fixture.Portfolio(market);
        await portfolio.RefreshAsync(portfolio.Load(), TestContext.Current.CancellationToken);
        var current = fixture.History.GetLatest()!;
        Assert.Equal(24m, current.ValueUsd);
        Assert.All(fixture.History.GetDetails(current.Id)!.Positions, detail =>
        {
            Assert.Equal("OLDUSD", detail.MarketPair);
            Assert.True(detail.IsAmbiguous);
            Assert.Equal(HistoryQuoteState.Cached, detail.QuoteState);
        });
        Assert.Empty(fixture.History.GetAssetSeries("BTC"));
    }
}
