using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Storage;

public sealed class WalletMigrationTests
{
    [Fact]
    public void InitializationIsIdempotentAndExplicitPathsKeepWalletsIndependent()
    {
        using var first = new TemporaryWallet();
        using var second = new TemporaryWallet();
        Assert.False(first.Database.Exists);
        first.Database.InitializeNew();
        first.Service.InsertCoin(new Coin(0, "FIRST", 1m, 2m, 0m));
        first.Database.InitializeNew();
        first.Database.ValidateCurrent();
        second.Database.InitializeNew();

        Assert.Equal("FIRST", Assert.Single(first.Service.GetAllCoins()).Symbol);
        Assert.Empty(second.Service.GetAllCoins());
        Assert.Empty(first.StagingFiles);
        using var connection = TemporaryWallet.Open(first.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(3L, TemporaryWallet.Scalar(connection, "PRAGMA user_version"));
        Assert.Equal(0x43494D32L, TemporaryWallet.Scalar(connection, "PRAGMA application_id"));
        Assert.Equal(1L, TemporaryWallet.Scalar(connection, "SELECT strict FROM pragma_table_list WHERE name = 'TB_CRYPTO_COINS'"));
    }

    [Fact]
    public void ImportsRecoverableLegacyValuesAndRetainsIdentifiersAndSequence()
    {
        using var files = new TemporaryWallet();
        var legacyPath = files.PathFor("legacy.db");
        using (var source = TemporaryWallet.CreateLegacy(legacyPath))
            TemporaryWallet.Execute(source, """
                INSERT INTO TB_CRYPTO_COINS VALUES (7,'SYN',9007199254740993,0.10000000000000002,-0.125);
                INSERT INTO TB_CRYPTO_COINS VALUES (21,'SYN',0.125,12345.0625,0);
                INSERT INTO TB_CRYPTO_COINS VALUES (30,'DELETED',1,1,0);
                DELETE FROM TB_CRYPTO_COINS WHERE Id = 30;
                """);
        var fingerprint = TemporaryWallet.Fingerprint(legacyPath);
        var legacyRepository = new CoinORM(new WalletDatabase(legacyPath));
        Assert.Throws<InvalidDataException>(() => legacyRepository.Insert(new Coin(0, "SYN", 1m, 1m, 0m)));
        Assert.Throws<InvalidDataException>(() => new WalletDatabase(legacyPath).InitializeNew());

        files.Database.ImportLegacy(legacyPath);
        files.Database.ValidateCurrent();
        var positions = files.Service.GetAllCoins();
        Assert.Collection(positions,
            first =>
            {
                Assert.Equal(7, first.Id);
                Assert.Equal(9007199254740993m, first.Quantity);
                Assert.Equal(0.10000000000000002m, first.AmountInvested);
                Assert.Equal(-0.125m, first.TargetProfitPrice);
            },
            second =>
            {
                Assert.Equal(21, second.Id);
                Assert.Equal(0.125m, second.Quantity);
                Assert.Equal(12345.0625m, second.AmountInvested);
                Assert.Equal(0m, second.TargetProfitPrice);
            });

        Assert.Throws<IOException>(() => files.Database.ImportLegacy(legacyPath));
        var subsequent = new Coin(0, "NEW", 1m, 1m, 0m);
        files.Service.InsertCoin(subsequent);
        Assert.Equal(31, subsequent.Id);

        var otherDestination = new WalletDatabase(files.PathFor("other.db"));
        Assert.Throws<InvalidDataException>(() => otherDestination.ImportLegacy(files.DatabasePath));
        Assert.False(otherDestination.Exists);
        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(legacyPath));
        Assert.Empty(files.StagingFiles);
    }

    [Fact]
    public void ImportsExactlyRepresentableLegacyTextWithMoreThanEightDecimalPlaces()
    {
        using var files = new TemporaryWallet();
        var sourcePath = files.PathFor("legacy.db");
        // Text that matches SQLite's numeric grammar normally coerces to a REAL in this schema.
        // An exactly parseable value with a trailing Unicode space remains TEXT.
        using (var source = TemporaryWallet.CreateLegacy(sourcePath))
        {
            TemporaryWallet.Execute(source, """
                INSERT INTO TB_CRYPTO_COINS VALUES (1, 'SYN',
                    '0.0000000000000000000000000001' || char(160),
                    '0.0000000000000000000000000001' || char(160), 0);
                """);
            Assert.Equal("text", TemporaryWallet.Scalar(source, "SELECT typeof(Quantity) FROM TB_CRYPTO_COINS"));
        }

        files.Database.ImportLegacy(sourcePath);
        Assert.Equal(0.0000000000000000000000000001m, files.Service.GetCoinById(1)!.Quantity);
        Assert.Equal(1m, files.Service.GetCoinById(1)!.AveragePurchaseValue);
    }

    [Theory]
    [InlineData("1e-70, 1, 0")]
    [InlineData("'invalid', 1, 0")]
    [InlineData("1, 0, 0")]
    [InlineData("1, 1, X'3031'")]
    public void InvalidLaterLegacyRowLeavesSourceIntactAndCreatesNoDestination(string values)
    {
        using var files = new TemporaryWallet();
        var sourcePath = files.PathFor("legacy.db");
        using (var source = TemporaryWallet.CreateLegacy(sourcePath))
            TemporaryWallet.Execute(source, $"""
                INSERT INTO TB_CRYPTO_COINS VALUES (1,'VALID',1,1,0);
                INSERT INTO TB_CRYPTO_COINS VALUES (2,'INVALID',{values});
                """);
        var fingerprint = TemporaryWallet.Fingerprint(sourcePath);

        Assert.Throws<InvalidDataException>(() => files.Database.ImportLegacy(sourcePath));
        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(sourcePath));
        Assert.False(files.Database.Exists);
        Assert.Empty(files.StagingFiles);
    }

    [Theory]
    [InlineData("ALTER TABLE TB_CRYPTO_COINS ADD COLUMN Other TEXT")]
    [InlineData("CREATE TABLE extra (Id INTEGER)")]
    [InlineData("PRAGMA user_version = 2")]
    public void RejectsIncompatibleLegacySchemas(string modification)
    {
        using var files = new TemporaryWallet();
        var sourcePath = files.PathFor("legacy.db");
        using (var source = TemporaryWallet.CreateLegacy(sourcePath))
            TemporaryWallet.Execute(source, modification);
        var fingerprint = TemporaryWallet.Fingerprint(sourcePath);
        Assert.Throws<InvalidDataException>(() => files.Database.ImportLegacy(sourcePath));
        Assert.False(files.Database.Exists);
        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(sourcePath));
    }

    [Fact]
    public void PreservesAnExistingCorruptOrUnsupportedDestination()
    {
        using var files = new TemporaryWallet();
        File.WriteAllText(files.DatabasePath, "not SQLite");
        var original = TemporaryWallet.Fingerprint(files.DatabasePath);
        Assert.Throws<SqliteException>(() => files.Database.InitializeNew());
        Assert.Equal(original, TemporaryWallet.Fingerprint(files.DatabasePath));

        var unsupported = new WalletDatabase(files.PathFor("unsupported.db"));
        unsupported.InitializeNew();
        using (var connection = TemporaryWallet.Open(unsupported.DatabasePath))
            TemporaryWallet.Execute(connection, "PRAGMA user_version = 99");
        var versioned = TemporaryWallet.Fingerprint(unsupported.DatabasePath);
        Assert.Throws<InvalidDataException>(() => unsupported.ValidateCurrent());
        Assert.Throws<InvalidDataException>(() => unsupported.InitializeNew());
        Assert.Equal(versioned, TemporaryWallet.Fingerprint(unsupported.DatabasePath));
    }

    [Fact]
    public void MissingAndInvalidPathsCannotCreateAnImplicitWallet()
    {
        using var files = new TemporaryWallet();
        Assert.Throws<ArgumentException>(() => new WalletDatabase("wallet.db"));
        Assert.Throws<FileNotFoundException>(() => files.Database.ValidateCurrent());
        Assert.Throws<FileNotFoundException>(() => files.Service.GetAllCoins());
        Assert.Throws<FileNotFoundException>(() => files.Database.ImportLegacy(files.PathFor("missing.db")));
        Assert.Throws<ArgumentException>(() => files.Database.ImportLegacy(files.DatabasePath));
        Assert.False(files.Database.Exists);

        var orphan = files.DatabasePath + "-wal";
        File.WriteAllText(orphan, "existing recovery file");
        Assert.Throws<IOException>(() => files.Database.InitializeNew());
        Assert.Equal("existing recovery file", File.ReadAllText(orphan));
        Assert.False(files.Database.Exists);
        Assert.Empty(files.StagingFiles);
    }
}
