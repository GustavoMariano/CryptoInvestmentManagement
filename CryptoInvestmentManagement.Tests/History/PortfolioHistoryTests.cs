using CryptoInvestmentManagement.Domain.History;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Tests.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CryptoInvestmentManagement.Tests.History;

public sealed class PortfolioHistoryTests
{
    private static readonly DateOnly FirstDay = new(2026, 11, 28);

    [Fact]
    public void DoesNotRecordByDefaultAndDisablingLeavesDataAvailableUntilExplicitClear()
    {
        using var fixture = new HistoryFixture();
        var portfolio = fixture.Portfolio();
        var coin = fixture.Insert("BTC", 1m, 100m, 150m);
        Assert.Equal(HistoryWriteState.Disabled, portfolio.Load().HistoryRecording!.State);
        Assert.Empty(fixture.History.GetSeries());
        Assert.Null(fixture.History.GetLatest());
        Assert.Null(fixture.History.GetDetails(FirstDay));

        fixture.Cache("BTC", 120m);
        fixture.Toggle(true);
        Assert.True(new LocalSettingsStore(fixture.Wallet.PathFor("settings.json")).Load().Settings.PortfolioHistoryEnabled);
        Assert.Equal(HistoryWriteState.Recorded, portfolio.Load().HistoryRecording!.State);
        fixture.Toggle(false);
        fixture.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(HistoryWriteState.Disabled, portfolio.Load().HistoryRecording!.State);
        Assert.Equal(FirstDay, Assert.Single(fixture.History.GetSeries()).ReferenceDate);

        Assert.Throws<UnauthorizedAccessException>(() => fixture.History.Clear(false));
        Assert.NotNull(fixture.History.GetDetails(FirstDay));
        Assert.Equal(1, fixture.History.Clear(true));
        Assert.Equal(0, fixture.History.Clear(true));
        Assert.Empty(fixture.History.GetSeries());
        Assert.NotNull(fixture.Wallet.Service.GetCoinById(coin.Id));
        Assert.Single(new GoalStore(fixture.Wallet.Database).GetAll());
        fixture.Wallet.Database.ValidateCurrent();
    }

    [Fact]
    public void WritesOnePerCivilDayKeepsTheLatestAssessmentAndDoesNotFillSkippedDates()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        var position = fixture.Insert(" btc ", 0.05m, 4000m);
        var quoteAt = fixture.Cache("BTC", 100000m);
        var portfolio = fixture.Portfolio();
        Assert.Equal(HistoryWriteState.Recorded, portfolio.Load().HistoryRecording!.State);
        var initial = fixture.History.GetDetails(FirstDay)!;
        Assert.Equal(new DateTimeOffset(2026, 11, 29, 2, 55, 0, TimeSpan.Zero), initial.Summary.EvaluatedAtUtc);
        Assert.Equal(-180, initial.Summary.LocalOffsetMinutes);
        Assert.Equal(FirstDay, initial.Summary.Id);

        fixture.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(HistoryWriteState.Recorded, portfolio.Load().HistoryRecording!.State);
        Assert.Equal(fixture.Clock.GetUtcNow(), Assert.Single(fixture.History.GetSeries()).EvaluatedAtUtc);
        Assert.Equal(4000m, Assert.Single(fixture.History.GetSeries()).InvestedUsd);
        Assert.Equal(5000m, Assert.Single(fixture.History.GetSeries()).ValueUsd);

        fixture.Clock.Advance(TimeSpan.FromMinutes(3));
        position.Quantity = 0.06m;
        position.AmountInvested = 5000m;
        fixture.Wallet.Service.UpdateCoin(position.Id, position);
        var reopened = fixture.NewService();
        Assert.Equal(HistoryWriteState.Recorded, fixture.Portfolio(history: reopened).Load().HistoryRecording!.State);
        var secondDay = FirstDay.AddDays(1);
        var series = reopened.GetSeries();
        Assert.Equal(new[] { FirstDay, secondDay }, series.Select(point => point.ReferenceDate));
        Assert.Equal(new decimal?[] { 4000m, 5000m }, series.Select(point => point.InvestedUsd));
        Assert.Equal(new decimal?[] { 5000m, 6000m }, series.Select(point => point.ValueUsd));
        Assert.Equal(new decimal?[] { 1000m, 1000m }, series.Select(point => point.ProfitUsd));
        Assert.Equal(new decimal?[] { 25m, 20m }, series.Select(point => point.ReturnPercentage));
        Assert.Equal(series[1], reopened.GetLatest());
        Assert.Equal(series[1], Assert.Single(reopened.GetSeries(secondDay)));
        Assert.Equal(series[0], Assert.Single(reopened.GetSeries(through: FirstDay)));
        Assert.Throws<ArgumentException>(() => reopened.GetSeries(secondDay, FirstDay));

        fixture.Clock.Advance(TimeSpan.FromDays(3));
        Assert.True(fixture.Wallet.Service.DeleteCoin(position.Id));
        Assert.Equal(HistoryWriteState.Recorded, portfolio.Load().HistoryRecording!.State);
        Assert.Equal(new[] { FirstDay, secondDay, secondDay.AddDays(3) }, reopened.GetSeries().Select(row => row.ReferenceDate));
        var detail = Assert.Single(reopened.GetDetails(FirstDay)!.Positions);
        Assert.Equal(position.Id, detail.PositionId);
        Assert.Equal(" btc ", detail.Symbol);
        Assert.Equal("BTCUSD", detail.MarketPair);
        Assert.Equal("Binance", detail.Source);
        Assert.Equal(quoteAt, detail.QuoteAtUtc);
        Assert.Equal(0.05m, detail.Quantity);
        Assert.Equal(80000m, detail.AveragePriceUsd);
        Assert.Equal(5000m, detail.ValueUsd);
        Assert.Equal(2, reopened.GetPositionSeries(position.Id).Count);
        Assert.Equal(new decimal?[] { 5000m, 6000m }, reopened.GetAssetSeries("btc").Select(row => row.ValueUsd));
        Assert.Empty(reopened.GetAssetSeries("ETH"));
        Assert.Throws<ArgumentException>(() => reopened.GetAssetSeries("bad symbol"));
    }

    [Fact]
    public void LatestUsesTheAssessmentTimeWhenAZoneChangeMovesTheCivilDayBackwards()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        fixture.Insert("BTC", 1m, 50m);
        var portfolio = fixture.Portfolio();
        fixture.Clock.ChangeZone(TimeZoneInfo.Utc);
        portfolio.Load();
        var utcDay = Assert.Single(fixture.History.GetSeries()).ReferenceDate;

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        fixture.Clock.ChangeZone(TimeZoneInfo.CreateCustomTimeZone("CIM test UTC-03", TimeSpan.FromHours(-3), "UTC-03", "UTC-03"));
        portfolio.Load();

        var latest = fixture.History.GetLatest();
        Assert.Equal(utcDay.AddDays(-1), latest!.ReferenceDate);
        Assert.Equal(-180, latest.LocalOffsetMinutes);
        Assert.Equal(fixture.Clock.GetUtcNow(), latest.EvaluatedAtUtc);
        Assert.Equal(new[] { utcDay.AddDays(-1), utcDay }, fixture.History.GetSeries().Select(row => row.ReferenceDate));
    }

    [Fact]
    public void ReopenedServicesCanRecordANewerAssessmentEvenAtTheSameClockTick()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        var coin = fixture.Insert("BTC", 1m, 50m);
        fixture.Cache("BTC", 55m);
        Assert.Equal(HistoryWriteState.Recorded, fixture.Portfolio().Load().HistoryRecording!.State);
        coin.AmountInvested = 51m;
        fixture.Wallet.Service.UpdateCoin(coin.Id, coin);
        Assert.Equal(HistoryWriteState.Recorded, fixture.Portfolio(history: fixture.NewService()).Load().HistoryRecording!.State);
        Assert.Equal(51m, Assert.Single(fixture.History.GetSeries()).InvestedUsd);
    }

    [Fact]
    public void DistinguishesEmptyUnavailableAndPartialWithStaleBinanceValuation()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        var market = fixture.Network.Service(_ => throw new InvalidOperationException("Unexpected HTTP"), out var requests);
        var portfolio = fixture.Portfolio(market);
        portfolio.Load();
        var empty = fixture.History.GetLatest()!;
        Assert.Equal(HistoryCoverage.Empty, empty.Coverage);
        Assert.Equal(0m, empty.ValueUsd);
        fixture.Insert("BTC", 2m, 50m);
        fixture.Insert("SYN", 2m, 100m);
        portfolio.Load();
        var unavailable = fixture.History.GetLatest()!;
        Assert.Equal(HistoryCoverage.Unavailable, unavailable.Coverage);
        Assert.Null(unavailable.ValueUsd);
        Assert.Null(unavailable.ValuedSubtotalUsd);

        fixture.Cache("BTC", 40m);
        fixture.Network.Clock.Advance(market.Options.QuoteLifetime + TimeSpan.FromTicks(1));
        portfolio.Load();
        Assert.Empty(requests.Requests);
        var partial = fixture.History.GetDetails(FirstDay)!;
        Assert.Equal(HistoryCoverage.Partial, partial.Summary.Coverage);
        Assert.Null(partial.Summary.ValueUsd);
        Assert.Null(partial.Summary.ProfitUsd);
        Assert.Null(partial.Summary.ReturnPercentage);
        Assert.Equal(80m, partial.Summary.ValuedSubtotalUsd);
        Assert.Equal(2, partial.Summary.PositionCount);
        Assert.Equal(1, partial.Summary.ValuedPositionCount);
        Assert.True(partial.Summary.UsesStaleQuotes);
        Assert.Equal(HistoryQuoteState.Stale, partial.Positions[0].QuoteState);
        Assert.Equal(HistoryQuoteState.Unavailable, partial.Positions[1].QuoteState);
        Assert.Null(partial.Positions[1].QuoteUsd);
        Assert.Null(partial.Positions[1].Source);
        Assert.True(Assert.Single(fixture.History.GetAssetSeries("BTC")).UsesStaleQuotes);
    }

    [Fact]
    public void ExtremePrecisionSurvivesReopeningTheWalletExactly()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        const decimal quantity = 0.0123456789012345678912345678m;
        const decimal invested = 9007199254740993.123456789m;
        var coin = fixture.Insert("BTC", 1m, invested);
        var second = fixture.Insert("SYN", quantity, 0.0246913578024691357824691356m);
        fixture.Cache("BTC", invested);
        var valuation = fixture.Portfolio().Load().Summary;
        var reopened = fixture.NewService().GetDetails(FirstDay)!;
        Assert.Equal(valuation.TotalInvested, reopened.Summary.InvestedUsd);
        var btc = Assert.Single(reopened.Positions, position => position.PositionId == coin.Id);
        Assert.Equal(invested, btc.InvestedUsd);
        Assert.Equal(invested, btc.QuoteUsd);
        Assert.Equal(quantity, Assert.Single(reopened.Positions, position => position.PositionId == second.Id).Quantity);

        using var connection = TemporaryWallet.Open(fixture.Wallet.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal("text", TemporaryWallet.Scalar(connection, "SELECT typeof(Invested) FROM TB_PORTFOLIO_HISTORY"));
    }

    [Fact]
    public void EarlyVersionOneSettingsLeaveHistoryDisabledAndInvalidValuesAreRejected()
    {
        using var fixture = new HistoryFixture();
        var path = fixture.Wallet.PathFor("settings.json");
        File.WriteAllText(path, """{"version":1,"autoRefreshEnabled":false,"autoRefreshMinutes":15}""");
        var previous = fixture.Settings.Load();
        Assert.Equal(new LocalSettings(false, 15), previous.Settings);
        Assert.Equal(SettingsLoadState.Loaded, previous.State);
        File.WriteAllText(path, """{"version":1,"autoRefreshEnabled":false,"autoRefreshMinutes":15,"portfolioHistoryEnabled":"true"}""");
        Assert.Equal(SettingsLoadState.Invalid, fixture.Settings.Load().State);
        Assert.Equal(HistoryWriteState.Disabled, fixture.Portfolio().Load().HistoryRecording!.State);
        fixture.Toggle(true);
        Assert.True(fixture.Settings.Load().Settings.PortfolioHistoryEnabled);
    }
}
