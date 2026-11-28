using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Cache;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Tests.Storage;
using Xunit;

namespace CryptoInvestmentManagement.Tests.MarketData;

public sealed class MarketCacheTests
{
    [Fact]
    public void MissingFileAndEmptyOperationsStayReadOnly()
    {
        using var environment = new MarketTestContext();
        Assert.Empty(environment.Cache.Read(new HashSet<string>()));
        Assert.Empty(environment.Cache.Read(new HashSet<string> { "BTC" }));
        environment.Cache.Save([]);
        Assert.False(File.Exists(environment.Path));
        Assert.Throws<ArgumentException>(() => new MarketQuoteCache("relative.db"));
    }

    [Fact]
    public void ReopenedCachePreservesExactDecimalsAndTimestamps()
    {
        using var environment = new MarketTestContext();
        var now = environment.Clock.GetUtcNow();
        var tiny = Price("BTC", 0.0000000000000000000000000001m, now);
        var large = Price("ETH", decimal.MaxValue, now);
        var converted = new MarketPrice("LINK", "LINKUSDT", 0.12345678901234567891m,
            now.AddTicks(-1), now, "USDTUSD", 0.99651987m);
        environment.Cache.Save([tiny, large, converted]);

        var reopened = environment.Cache;
        Assert.Equal(new[] { tiny, large, converted }, reopened.Read(new HashSet<string> { "BTC", "ETH", "LINK" })
            .OrderBy(quote => quote.Symbol));
        Assert.Equal(tiny, Assert.Single(reopened.Read(new HashSet<string> { "BTC" })));
        using var connection = TemporaryWallet.Open(environment.Path);
        Assert.Equal("0.0000000000000000000000000001",
            TemporaryWallet.Scalar(connection, "SELECT Price FROM BinanceQuotes WHERE Symbol = 'BTC'"));
    }

    [Fact]
    public void NewerMarketTimestampWinsBeforeRetrievalTimestamp()
    {
        using var environment = new MarketTestContext();
        var now = environment.Clock.GetUtcNow();
        var current = Price("BTC", 2m, now);
        environment.Cache.Save([current]);
        environment.Cache.Save([current with { Price = 9m, RequestedAtUtc = now.AddSeconds(-1), RetrievedAtUtc = now.AddSeconds(5) }]);
        environment.Cache.Save([current with { Price = 10m }]);
        Assert.Equal(current, Assert.Single(environment.Cache.Read(new HashSet<string> { "BTC" })));

        var newer = current with { Price = 3m, RetrievedAtUtc = now.AddSeconds(1) };
        environment.Cache.Save([newer]);
        Assert.Equal(newer, Assert.Single(environment.Cache.Read(new HashSet<string> { "BTC" })));
    }

    [Fact]
    public async Task ConcurrentWritersKeepTheNewestGoodQuote()
    {
        using var environment = new MarketTestContext();
        var now = environment.Clock.GetUtcNow();
        var fixtures = Enumerable.Range(1, 8).Reverse().Select(index => Price("BTC", index, now.AddTicks(index))).ToArray();
        await Task.WhenAll(fixtures.Select(quote => Task.Run(() => environment.Cache.Save([quote]), TestContext.Current.CancellationToken)));
        Assert.Equal(fixtures[0], Assert.Single(environment.Cache.Read(new HashSet<string> { "BTC" })));
    }

    [Theory]
    [InlineData("Price = '1.50'")]
    [InlineData("Price = 'bad', RequestedTicks = 3155378975999999999")]
    [InlineData("Price = '-1'")]
    [InlineData("RequestedTicks = -1")]
    [InlineData("RetrievedTicks = -1")]
    [InlineData("Pair = ' '")]
    [InlineData("ConversionPair = 'USDTUSD', UsdPerUsdt = '0'")]
    public void MalformedRowsAreSkippedAndCanBeReplacedByGoodData(string invalid)
    {
        using var environment = new MarketTestContext();
        var quote = Price("BTC", 1m, environment.Clock.GetUtcNow());
        var other = Price("ETH", 2m, environment.Clock.GetUtcNow());
        environment.Cache.Save([quote, other]);
        using (var connection = TemporaryWallet.Open(environment.Path))
            TemporaryWallet.Execute(connection, $"UPDATE BinanceQuotes SET {invalid} WHERE Symbol = 'BTC'");
        Assert.Equal(other, Assert.Single(environment.Cache.Read(new HashSet<string> { "BTC", "ETH" })));
        var replacement = quote with { Price = 4m, RetrievedAtUtc = quote.RetrievedAtUtc.AddTicks(1) };
        environment.Cache.Save([replacement]);
        Assert.Equal(replacement, Assert.Single(environment.Cache.Read(new HashSet<string> { "BTC" })));
    }

    [Fact]
    public void RejectsInvalidInputAndAnExistingWalletAtTheCachePath()
    {
        using var files = new TemporaryWallet();
        var cache = new MarketQuoteCache(files.DatabasePath);
        files.Database.InitializeNew();
        var original = TemporaryWallet.Fingerprint(files.DatabasePath);
        var quote = Price("BTC", 1m, DateTimeOffset.UtcNow);
        Assert.Throws<ArgumentException>(() => cache.Save([quote with { Price = 0m }]));
        Assert.Throws<InvalidDataException>(() => cache.Save([quote]));
        Assert.Throws<InvalidDataException>(() => cache.Read(new HashSet<string> { "BTC" }));
        Assert.Equal(original, TemporaryWallet.Fingerprint(files.DatabasePath));
    }

    [Fact]
    public void PreviousMarketCacheCannotBeTreatedAsBinanceData()
    {
        using var environment = new MarketTestContext();
        using (var old = TemporaryWallet.Open(environment.Path, Microsoft.Data.Sqlite.SqliteOpenMode.ReadWriteCreate))
            TemporaryWallet.Execute(old, """
                PRAGMA application_id = 1128877393;
                PRAGMA user_version = 1;
                CREATE TABLE MarketQuotes (Symbol TEXT, Price TEXT);
                INSERT INTO MarketQuotes VALUES ('BTC','8.25');
                """);

        var before = TemporaryWallet.Fingerprint(environment.Path);
        var service = environment.Service(_ => throw new InvalidOperationException("No request expected"), out _);
        var result = service.ReadCached(["BTC"]);
        Assert.Null(result.ForSymbol("BTC").Price);
        Assert.Equal(MarketError.CacheUnavailable, Assert.Single(result.Failures).Error);
        Assert.Throws<InvalidDataException>(() =>
            environment.Cache.Save([Price("BTC", 10m, environment.Clock.GetUtcNow())]));
        Assert.Equal(before, TemporaryWallet.Fingerprint(environment.Path));
    }

    internal static MarketPrice Price(string symbol, decimal price, DateTimeOffset moment) =>
        new(symbol, symbol + "USD", price, moment, moment);
}
