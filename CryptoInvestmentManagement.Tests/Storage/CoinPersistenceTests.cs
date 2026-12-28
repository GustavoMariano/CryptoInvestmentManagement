using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Infra;
using CryptoInvestmentManagement.Infra.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Storage;

public sealed class CoinPersistenceTests
{
    [Fact]
    public void ServicePerformsCrudAndKeepsDuplicatePositionsIndependent()
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        var service = files.Service;
        var first = new Coin(0, "SYN", 2m, 5m, -0.125m);
        var second = new Coin(0, "SYN", 8m, 12m, 0m);

        Assert.True(service.InsertCoin(first));
        Assert.True(service.InsertCoin(second));
        Assert.True(first.Id > 0);
        Assert.True(second.Id > first.Id);
        Assert.Equal([first.Id, second.Id], service.GetAllCoins().Select(coin => coin.Id));
        Assert.Null(service.GetCoinById(40));

        var detached = Assert.IsType<Coin>(service.GetCoinById(first.Id));
        Assert.Equal(2.5m, detached.AveragePurchaseValue);
        detached.AmountInvested = 99m;
        var detachedFromList = service.GetAllCoins()[0];
        detachedFromList.Symbol = "OTHER";
        Assert.Equal(5m, service.GetCoinById(first.Id)!.AmountInvested);
        Assert.Equal("SYN", service.GetCoinById(first.Id)!.Symbol);

        Assert.True(service.UpdateCoin(first.Id, new Coin(second.Id, "EDIT", 3m, 12m, -0.25m)));
        var edited = Assert.IsType<Coin>(service.GetCoinById(first.Id));
        Assert.Equal(first.Id, edited.Id);
        Assert.Equal("EDIT", edited.Symbol);
        Assert.Equal(3m, edited.Quantity);
        Assert.Equal(12m, edited.AmountInvested);
        Assert.Equal(4m, edited.AveragePurchaseValue);
        Assert.Equal(-0.25m, edited.TargetProfitPrice);
        Assert.Equal(8m, service.GetCoinById(second.Id)!.Quantity);
        var portfolio = PortfolioCalculator.Calculate(service.GetAllCoins().Select(coin => (coin, (decimal?)2m)));
        Assert.Collection(portfolio.Positions,
            firstRow =>
            {
                Assert.Equal(50m, firstRow.InvestedWeightPercentage);
                Assert.Equal(27.272727272727272727272727273m, firstRow.AssetWeightPercentage);
            },
            secondRow =>
            {
                Assert.Equal(50m, secondRow.InvestedWeightPercentage);
                Assert.Equal(72.727272727272727272727272727m, secondRow.AssetWeightPercentage);
            });
        Assert.False(service.UpdateCoin(40, second));

        Assert.True(service.DeleteCoin(first.Id));
        Assert.False(service.DeleteCoin(first.Id));
        Assert.Null(service.GetCoinById(first.Id));
        Assert.Equal(second.Id, Assert.Single(service.GetAllCoins()).Id);
    }

    [Theory]
    [InlineData(null, "1", "1")]
    [InlineData("  ", "1", "1")]
    [InlineData("SYN\0", "1", "1")]
    [InlineData("SYN", "0", "1")]
    [InlineData("SYN", "-1", "1")]
    [InlineData("SYN", "1", "0")]
    [InlineData("SYN", "1", "-1")]
    [InlineData("SYN", "0.0000000000000000000000000001", "79228162514264337593543950335")]
    public void RejectsInvalidInsertAndUpdateBeforePersisting(string? symbol, string quantity, string cost)
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        var service = files.Service;
        var original = new Coin(0, "OK", 1m, 1m, 0m);
        service.InsertCoin(original);
        var invalid = new Coin(0, symbol,
            decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture),
            decimal.Parse(cost, System.Globalization.CultureInfo.InvariantCulture), 0m);

        Assert.Throws<ArgumentException>(() => service.InsertCoin(invalid));
        Assert.Throws<ArgumentException>(() => service.UpdateCoin(original.Id, invalid));
        Assert.Equal("OK", Assert.Single(service.GetAllCoins()).Symbol);
    }

    [Fact]
    public void RejectsNullAndExplicitIdentityForInsert()
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        var repository = new CoinORM(files.Database);
        Assert.Throws<ArgumentNullException>(() => repository.Insert(null!));
        Assert.Throws<ArgumentNullException>(() => repository.Update(1, null!));
        Assert.Throws<ArgumentException>(() => repository.Insert(new Coin(1, "SYN", 1m, 1m, 0m)));
        Assert.Empty(repository.GetAllCoins());
    }

    [Fact]
    public void StoresTheEntireSupportedDecimalRangeAsCanonicalText()
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        const decimal tiny = 0.0000000000000000000000000001m;
        var positions = new[]
        {
            new Coin(0, "TINY", tiny, tiny, -tiny),
            new Coin(0, "LARGE", 1m, decimal.MaxValue, decimal.MinValue),
            new Coin(0, "FRACTION", 999999999.1234567890123456789m, 123.123456789123456789m, 0.1234567891234567891234567891m),
            new Coin(0, "SCALE", decimal.MaxValue, decimal.MaxValue, new decimal(0, 0, 0, true, 28)),
            new Coin(0, "LOWPRICE", 1m, tiny, 1.23000m)
        };
        foreach (var position in positions)
            files.Service.InsertCoin(position);

        var reopened = files.Service.GetAllCoins();
        Assert.Equal(positions.Select(Values), reopened.Select(Values));

        using var connection = TemporaryWallet.Open(files.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal("text|text|text",
            TemporaryWallet.Scalar(connection, """
                SELECT typeof(Quantity) || '|' || typeof(AmountInvested) || '|' || typeof(TargetProfitPrice)
                FROM TB_CRYPTO_COINS WHERE Symbol = 'LARGE'
                """));
        Assert.Equal("0.0000000000000000000000000001",
            TemporaryWallet.Scalar(connection, "SELECT Quantity FROM TB_CRYPTO_COINS WHERE Symbol = 'TINY'"));
        Assert.Equal("79228162514264337593543950335",
            TemporaryWallet.Scalar(connection, "SELECT AmountInvested FROM TB_CRYPTO_COINS WHERE Symbol = 'LARGE'"));
        Assert.Equal("0", TemporaryWallet.Scalar(connection, "SELECT TargetProfitPrice FROM TB_CRYPTO_COINS WHERE Symbol = 'SCALE'"));
        Assert.Equal("1.23", TemporaryWallet.Scalar(connection, "SELECT TargetProfitPrice FROM TB_CRYPTO_COINS WHERE Symbol = 'LOWPRICE'"));
        Assert.Null(TemporaryWallet.Scalar(connection, "SELECT name FROM pragma_table_info('TB_CRYPTO_COINS') WHERE name = 'AveragePurchaseValue'"));
    }

    [Theory]
    [InlineData("NULL, '1', '1', '0'")]
    [InlineData("'  ', '1', '1', '0'")]
    [InlineData("'SYN', '0', '1', '0'")]
    [InlineData("'SYN', '-1', '1', '0'")]
    [InlineData("'SYN', '01', '1', '0'")]
    [InlineData("'SYN', '1.0', '1', '0'")]
    [InlineData("'SYN', '1', '1e-8', '0'")]
    [InlineData("'SYN', '1', '2,3', '0'")]
    [InlineData("'SYN', '1', '1', '-0'")]
    [InlineData("'SYN', '1', '1', '.05'")]
    [InlineData("'SYN', X'3132', '1', '0'")]
    [InlineData("'SYN', '0.00000000000000000000000000001', '1', '0'")]
    [InlineData("'SYN', '1', '79228162514264337593543950336', '0'")]
    [InlineData("'SYN', '1', '1', '-7.9228162514264337593543950336'")]
    public void SqliteRejectsInvalidPhysicalValues(string values)
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        using var connection = TemporaryWallet.Open(files.DatabasePath);
        var error = Assert.Throws<SqliteException>(() => TemporaryWallet.Execute(connection,
            $"INSERT INTO TB_CRYPTO_COINS (Symbol, Quantity, AmountInvested, TargetProfitPrice) VALUES ({values})"));
        Assert.Equal(19, error.SqliteErrorCode);
        Assert.Empty(files.Service.GetAllCoins());
    }

    [Fact]
    public void EfPreservesTheSqliteErrorAndFailedWriteDoesNotChangeTheWallet()
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        using (var connection = TemporaryWallet.Open(files.DatabasePath))
            TemporaryWallet.Execute(connection, """
                INSERT INTO TB_CRYPTO_COINS (Id, Symbol, Quantity, AmountInvested)
                VALUES (2147483647, 'LAST', '1', '1')
                """);

        var error = Assert.Throws<DbUpdateException>(() => files.Service.InsertCoin(new Coin(0, "SYN", 1m, 1m, 0m)));
        Assert.Equal(19, Assert.IsType<SqliteException>(error.InnerException).SqliteErrorCode);
        Assert.Equal(int.MaxValue, Assert.Single(files.Service.GetAllCoins()).Id);
    }

    [Fact]
    public void ContextUsesItsExplicitIsolatedConnectionAndSupportsTrackedEdits()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        TemporaryWallet.Execute(connection, """
            CREATE TABLE TB_CRYPTO_COINS (
                Id INTEGER PRIMARY KEY, Symbol TEXT, Quantity TEXT, AmountInvested TEXT, TargetProfitPrice TEXT
            ) STRICT
            """);
        var options = new DbContextOptionsBuilder<CryptoInvestmentManagementDBContext>().UseSqlite(connection).Options;
        using (var writer = new CryptoInvestmentManagementDBContext(options))
        {
            writer.Coins.Add(new Coin(0, "SYN", 2m, 5m, 0m));
            writer.SaveChanges();
        }

        using var reader = new CryptoInvestmentManagementDBContext(options);
        var detached = reader.Coins.AsNoTracking().Single();
        Assert.Empty(reader.ChangeTracker.Entries());
        var tracked = reader.Coins.Find(detached.Id)!;
        Assert.NotSame(detached, tracked);
        tracked.AmountInvested = 11m;
        reader.SaveChanges();
        Assert.Equal("11", TemporaryWallet.Scalar(connection, "SELECT AmountInvested FROM TB_CRYPTO_COINS"));
    }

    private static (int, string?, decimal, decimal?, decimal) Values(Coin position) =>
        (position.Id, position.Symbol, position.Quantity, position.AmountInvested, position.TargetProfitPrice);
}
