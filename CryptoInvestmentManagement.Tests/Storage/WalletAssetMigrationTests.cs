using CryptoInvestmentManagement.Domain.Coins;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Storage;

public sealed class WalletAssetMigrationTests
{
    private const string VersionOneSchema = """
        CREATE TABLE TB_CRYPTO_COINS (
            Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT CHECK (Id BETWEEN 1 AND 2147483647),
            Symbol TEXT NOT NULL CHECK (length(trim(Symbol, char(9, 10, 11, 12, 13, 32))) > 0 AND instr(Symbol, char(0)) = 0),
            Quantity TEXT NOT NULL CHECK (length(Quantity) BETWEEN 1 AND 30 AND Quantity <> '0'
        AND Quantity NOT GLOB '*[^0-9.]*' AND json_valid('[' || Quantity || ']')
        AND (instr(Quantity, '.') = 0 OR (length(Quantity) - instr(Quantity, '.') <= 28 AND substr(Quantity, -1) <> '0'))
        AND (length(ltrim(replace(ltrim(Quantity, '-'), '.', ''), '0')) < 29 OR (length(ltrim(replace(ltrim(Quantity, '-'), '.', ''), '0')) = 29 AND ltrim(replace(ltrim(Quantity, '-'), '.', ''), '0') <= '79228162514264337593543950335' COLLATE BINARY))),
            AmountInvested TEXT NOT NULL CHECK (length(AmountInvested) BETWEEN 1 AND 30 AND AmountInvested <> '0'
        AND AmountInvested NOT GLOB '*[^0-9.]*' AND json_valid('[' || AmountInvested || ']')
        AND (instr(AmountInvested, '.') = 0 OR (length(AmountInvested) - instr(AmountInvested, '.') <= 28 AND substr(AmountInvested, -1) <> '0'))
        AND (length(ltrim(replace(ltrim(AmountInvested, '-'), '.', ''), '0')) < 29 OR (length(ltrim(replace(ltrim(AmountInvested, '-'), '.', ''), '0')) = 29 AND ltrim(replace(ltrim(AmountInvested, '-'), '.', ''), '0') <= '79228162514264337593543950335' COLLATE BINARY))),
            TargetProfitPrice TEXT NOT NULL DEFAULT '0' CHECK (length(TargetProfitPrice) BETWEEN 1 AND 31 AND TargetProfitPrice <> '-0'
        AND TargetProfitPrice NOT GLOB '*[^0-9.-]*' AND json_valid('[' || TargetProfitPrice || ']')
        AND (instr(TargetProfitPrice, '.') = 0 OR (length(TargetProfitPrice) - instr(TargetProfitPrice, '.') <= 28 AND substr(TargetProfitPrice, -1) <> '0'))
        AND (length(ltrim(replace(ltrim(TargetProfitPrice, '-'), '.', ''), '0')) < 29 OR (length(ltrim(replace(ltrim(TargetProfitPrice, '-'), '.', ''), '0')) = 29 AND ltrim(replace(ltrim(TargetProfitPrice, '-'), '.', ''), '0') <= '79228162514264337593543950335' COLLATE BINARY)))
        ) STRICT
        """;

    private const string HistoricalColumn = """
        MarketAssetId TEXT CHECK (MarketAssetId IS NULL OR
            (length(MarketAssetId) BETWEEN 1 AND 16 AND MarketAssetId NOT GLOB '*[^0-9]*'
             AND MarketAssetId NOT GLOB '0*' AND instr(MarketAssetId, char(0)) = 0))
        """;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void UpgradesExistingWalletWithoutRewritingPositionsAndPreservesTheSequence(int version)
    {
        using var files = new TemporaryWallet();
        CreatePrevious(files.DatabasePath, version);
        files.Database.InitializeNew();
        var position = Assert.IsType<Coin>(files.Service.GetCoinById(7));
        Assert.Equal(" btc ", position.Symbol);
        var layoutBefore = Layout(files);

        var backup = files.PathFor("previous.db");
        files.Database.CreateBackup(backup);
        files.Database.ValidateOrUpgrade();
        files.Database.ValidateOrUpgrade();
        Assert.Equal(((string)layoutBefore!).Replace("AmountInvested TEXT NOT NULL", "AmountInvested TEXT", StringComparison.Ordinal)
            .ReplaceLineEndings("\n"), ((string)Layout(files)!).ReplaceLineEndings("\n"));
        using (var connection = TemporaryWallet.Open(files.DatabasePath, SqliteOpenMode.ReadOnly))
        {
            Assert.Equal(8L, TemporaryWallet.Scalar(connection, "PRAGMA user_version"));
            if (version == 2)
                Assert.Equal("48543", TemporaryWallet.Scalar(connection, "SELECT MarketAssetId FROM TB_CRYPTO_COINS WHERE Id = 7"));
        }

        var current = Assert.IsType<Coin>(files.Service.GetCoinById(7));
        Assert.Equal((position.Id, position.Symbol, position.Quantity, position.AmountInvested, position.TargetProfitPrice),
            (current.Id, current.Symbol, current.Quantity, current.AmountInvested, current.TargetProfitPrice));
        Assert.Equal(0.0123456789012345678912345678m, current.Quantity);
        Assert.Equal(-0.012345678m, current.TargetProfitPrice);

        var another = new Coin(0, " btc ", 1m, 2m, 0m);
        Assert.True(files.Service.InsertCoin(another));
        Assert.Equal(31, another.Id);
        current.AmountInvested = 4m;
        Assert.True(files.Service.UpdateCoin(current.Id, current));
        if (version == 2)
        {
            using var connection = TemporaryWallet.Open(files.DatabasePath, SqliteOpenMode.ReadOnly);
            Assert.Equal("48543", TemporaryWallet.Scalar(connection, "SELECT MarketAssetId FROM TB_CRYPTO_COINS WHERE Id = 7"));
            Assert.Null(TemporaryWallet.Scalar(connection, "SELECT MarketAssetId FROM TB_CRYPTO_COINS WHERE Id = 31") as string);
        }

        files.Database.RestoreBackup(backup);
        Assert.Equal(position.AmountInvested, Assert.Single(files.Service.GetAllCoins()).AmountInvested);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void InterruptedUpgradeRollsBackAndCanBeRetried(int version)
    {
        using var files = new TemporaryWallet();
        CreatePrevious(files.DatabasePath, version);
        var before = TemporaryWallet.Fingerprint(files.DatabasePath);
        using (var connection = TemporaryWallet.Open(files.DatabasePath, SqliteOpenMode.ReadOnly))
        using (var reader = connection.BeginTransaction(deferred: true))
        using (var command = connection.CreateCommand())
        {
            command.Transaction = reader;
            command.CommandText = "SELECT Symbol FROM TB_CRYPTO_COINS WHERE Id = 7";
            Assert.Equal(" btc ", command.ExecuteScalar());
            Assert.Throws<SqliteException>(files.Database.ValidateOrUpgrade);
        }
        Assert.Equal(before, TemporaryWallet.Fingerprint(files.DatabasePath));
        files.Database.ValidateOrUpgrade();
        Assert.Equal(7, Assert.Single(files.Service.GetAllCoins()).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoresV2BackupIntoFreshLayoutWithoutLosingHistoricalField(bool existing)
    {
        using var files = new TemporaryWallet();
        var older = files.PathFor("v2.db");
        CreatePrevious(older, 2);
        var fingerprint = TemporaryWallet.Fingerprint(older);
        if (existing)
            files.Database.InitializeNew();

        files.Database.RestoreBackup(older);
        files.Database.ValidateCurrent();
        var coin = Assert.Single(files.Service.GetAllCoins());
        Assert.Equal(" btc ", coin.Symbol);
        Assert.Equal(7, coin.Id);
        using var connection = TemporaryWallet.Open(files.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal("48543", TemporaryWallet.Scalar(connection, "SELECT MarketAssetId FROM TB_CRYPTO_COINS WHERE Id = 7"));
        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(older));
    }

    [Fact]
    public void NewWalletHasOnlyTheFinancialColumns()
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        using var connection = TemporaryWallet.Open(files.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(5L, TemporaryWallet.Scalar(connection, "SELECT COUNT(*) FROM pragma_table_info('TB_CRYPTO_COINS')"));
    }

    private static object? Layout(TemporaryWallet wallet)
    {
        using var connection = TemporaryWallet.Open(wallet.DatabasePath, SqliteOpenMode.ReadOnly);
        return TemporaryWallet.Scalar(connection, "SELECT sql FROM sqlite_schema WHERE name = 'TB_CRYPTO_COINS'");
    }

    internal static void CreatePrevious(string path, int version)
    {
        using var connection = TemporaryWallet.Open(path, SqliteOpenMode.ReadWriteCreate);
        var schema = version == 2
            ? $"{VersionOneSchema[..VersionOneSchema.LastIndexOf(')')].TrimEnd()},\n    {HistoricalColumn}\n) STRICT"
            : VersionOneSchema;
        TemporaryWallet.Execute(connection, schema + $"""
            ;
            PRAGMA application_id = 1128877362;
            PRAGMA user_version = {version};
            INSERT INTO TB_CRYPTO_COINS (Id,Symbol,Quantity,AmountInvested,TargetProfitPrice)
            VALUES (7, ' btc ', '0.0123456789012345678912345678', '0.0246913578024691357824691356', '-0.012345678'),
                   (30, 'DELETED', '1', '2', '0');
            DELETE FROM TB_CRYPTO_COINS WHERE Id = 30;
            """);
        if (version == 2)
            TemporaryWallet.Execute(connection, "UPDATE TB_CRYPTO_COINS SET MarketAssetId = '48543' WHERE Id = 7");
    }
}
