using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Storage;

public sealed class WalletBackupTests
{
    [Fact]
    public void ConfirmedBackupOverwritePromotesAValidatedCopyAndRefusesRecoveryFiles()
    {
        using var source = new TemporaryWallet();
        source.Database.InitializeNew();
        source.Service.InsertCoin(new Coin(0, "SOURCE", 1m, 2m, 0m));
        var backup = source.PathFor("confirmed.db");
        File.WriteAllText(backup, "previous archive");
        Assert.Throws<IOException>(() => source.Database.CreateBackup(backup));
        Assert.Equal("previous archive", File.ReadAllText(backup));

        source.Database.CreateBackup(backup, overwrite: true);
        source.Database.ValidateBackup(backup);
        var fingerprint = TemporaryWallet.Fingerprint(backup);
        File.WriteAllText(backup + "-wal", "pending recovery");
        Assert.Throws<IOException>(() => source.Database.CreateBackup(backup, overwrite: true));
        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(backup));
    }

    [Fact]
    public void StartupRestoreWritesANewWalletAndRefusesToReplaceAnExistingOne()
    {
        using var source = new TemporaryWallet();
        using var destination = new TemporaryWallet();
        source.Database.InitializeNew();
        source.Service.InsertCoin(new Coin(0, "BACKUP", 1m, 2m, 0m));
        var backup = source.PathFor("snapshot.db");
        source.Database.CreateBackup(backup);

        destination.Database.RestoreBackupToNewWallet(backup);
        var recovered = Assert.Single(destination.Service.GetAllCoins());
        Assert.Equal("BACKUP", recovered.Symbol);
        destination.Service.UpdateCoin(recovered.Id, new Coin(0, "LIVE", 3m, 4m, 0m));
        var fingerprint = TemporaryWallet.Fingerprint(destination.DatabasePath);

        Assert.ThrowsAny<IOException>(() => destination.Database.RestoreBackupToNewWallet(backup));
        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(destination.DatabasePath));
        Assert.Equal("LIVE", Assert.Single(destination.Service.GetAllCoins()).Symbol);
    }

    [Fact]
    public void BackupRestoresPositionValuesAndTheSequenceIntoExistingAndNewWallets()
    {
        using var source = new TemporaryWallet();
        using var destination = new TemporaryWallet();
        var backup = source.PathFor("snapshot.db");
        source.Database.InitializeNew();
        var position = new Coin(0, "SYN", 1.234567891123m, 9.876543217654m, -0.000000000092m);
        var other = new Coin(0, "SYN", 1m, 1m, 2m);
        var removed = new Coin(0, "REMOVED", 1m, 1m, 0m);
        source.Service.InsertCoin(position);
        source.Service.InsertCoin(other);
        source.Service.InsertCoin(removed);
        source.Service.DeleteCoin(removed.Id);
        var beforeBackup = TemporaryWallet.Fingerprint(source.DatabasePath);
        source.Database.CreateBackup(backup);
        var backupFingerprint = TemporaryWallet.Fingerprint(backup);
        Assert.Equal(beforeBackup, TemporaryWallet.Fingerprint(source.DatabasePath));

        source.Service.DeleteCoin(other.Id);
        source.Service.UpdateCoin(position.Id, new Coin(0, "EDIT", 2m, 3m, 1m));
        source.Database.RestoreBackup(backup);
        destination.Database.RestoreBackup(backup);
        foreach (var wallet in new[] { source.Database, destination.Database })
        {
            wallet.ValidateCurrent();
            var repository = new CoinORM(wallet);
            Assert.Equal(new[] { Values(position), Values(other) }, repository.GetAllCoins().Select(Values));
            var inserted = new Coin(0, "NEXT", 1m, 1m, 0m);
            repository.Insert(inserted);
            Assert.Equal(removed.Id + 1, inserted.Id);
        }

        Assert.Equal(backupFingerprint, TemporaryWallet.Fingerprint(backup));
        Assert.Empty(source.StagingFiles);
        Assert.Empty(destination.StagingFiles);
    }

    [Fact]
    public void BackupIncludesCommittedPagesThatAreStillInTheWal()
    {
        using var files = new TemporaryWallet();
        using var restored = new TemporaryWallet();
        files.Database.InitializeNew();
        var backup = files.PathFor("snapshot.db");

        using var writer = TemporaryWallet.Open(files.DatabasePath);
        Assert.Equal("wal", TemporaryWallet.Scalar(writer, "PRAGMA journal_mode = WAL"));
        TemporaryWallet.Execute(writer, """
            PRAGMA wal_autocheckpoint = 0;
            INSERT INTO TB_CRYPTO_COINS (Symbol, Quantity, AmountInvested, TargetProfitPrice)
            VALUES ('WAL', '0.000000000123456789', '0.000000000123456789', '-0.1');
            """);
        Assert.True(new FileInfo(files.DatabasePath + "-wal").Length > 32);

        files.Database.CreateBackup(backup);
        Assert.False(File.Exists(backup + "-wal"));
        Assert.False(File.Exists(backup + "-shm"));
        restored.Database.RestoreBackup(backup);
        var recovered = Assert.Single(restored.Service.GetAllCoins());
        Assert.Equal("WAL", recovered.Symbol);
        Assert.Equal(0.000000000123456789m, recovered.Quantity);
        Assert.Equal(-0.1m, recovered.TargetProfitPrice);
    }

    [Fact]
    public void BackupAndRestoreRejectInvalidPathsAndRefuseToOverwrite()
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        var backup = files.PathFor("snapshot.db");
        files.Database.CreateBackup(backup);
        var fingerprint = TemporaryWallet.Fingerprint(backup);
        Assert.Throws<IOException>(() => files.Database.CreateBackup(backup));
        Assert.Throws<ArgumentException>(() => files.Database.CreateBackup(files.DatabasePath));
        Assert.Throws<ArgumentException>(() => files.Database.RestoreBackup(files.DatabasePath));
        Assert.Throws<ArgumentException>(() => files.Database.CreateBackup("relative.db"));
        Assert.Throws<DirectoryNotFoundException>(() => files.Database.CreateBackup(files.PathFor("absent/snapshot.db")));
        Assert.Throws<FileNotFoundException>(() => files.Database.RestoreBackup(files.PathFor("missing.db")));
        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(backup));
        Assert.Empty(files.StagingFiles);
    }

    [Fact]
    public void CorruptOrLegacyBackupDoesNotReplaceAnExistingWallet()
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        files.Service.InsertCoin(new Coin(0, "CURRENT", 1m, 1m, 0m));
        var before = TemporaryWallet.Fingerprint(files.DatabasePath);
        var corrupt = files.PathFor("corrupt.db");
        File.WriteAllText(corrupt, "not SQLite");
        var legacy = files.PathFor("legacy.db");
        using (TemporaryWallet.CreateLegacy(legacy))
        {
        }

        Assert.Throws<SqliteException>(() => files.Database.RestoreBackup(corrupt));
        Assert.Throws<InvalidDataException>(() => files.Database.RestoreBackup(legacy));
        Assert.Equal(before, TemporaryWallet.Fingerprint(files.DatabasePath));
        Assert.Equal("CURRENT", Assert.Single(files.Service.GetAllCoins()).Symbol);
    }

    [Fact]
    public void AttemptingToBackUpAnUnsupportedWalletLeavesNoArtifact()
    {
        using var files = new TemporaryWallet();
        using (TemporaryWallet.CreateLegacy(files.DatabasePath))
        {
        }

        var fingerprint = TemporaryWallet.Fingerprint(files.DatabasePath);
        var backup = files.PathFor("snapshot.db");
        Assert.Throws<InvalidDataException>(() => files.Database.CreateBackup(backup));
        Assert.False(File.Exists(backup));
        Assert.Empty(files.StagingFiles);
        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(files.DatabasePath));
    }

    [Fact]
    public void FailedRestoreCommitRollsBackTheReplacement()
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        var original = new Coin(0, "ORIGINAL", 1m, 2m, 0m);
        files.Service.InsertCoin(original);
        var backup = files.PathFor("snapshot.db");
        files.Database.CreateBackup(backup);
        files.Service.UpdateCoin(original.Id, new Coin(0, "CURRENT", 2m, 7m, 1m));
        var fingerprint = TemporaryWallet.Fingerprint(files.DatabasePath);

        using (var reader = TemporaryWallet.Open(files.DatabasePath, SqliteOpenMode.ReadOnly))
        using (var transaction = reader.BeginTransaction(deferred: true))
        using (var command = reader.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT Symbol FROM TB_CRYPTO_COINS";
            Assert.Equal("CURRENT", command.ExecuteScalar());
            var error = Assert.Throws<SqliteException>(() => files.Database.RestoreBackup(backup));
            Assert.Equal(5, error.SqliteErrorCode);
        }

        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(files.DatabasePath));
        Assert.Equal("CURRENT", Assert.Single(files.Service.GetAllCoins()).Symbol);
        files.Database.RestoreBackup(backup);
        Assert.Equal("ORIGINAL", Assert.Single(files.Service.GetAllCoins()).Symbol);
    }

    [Fact]
    public void ActiveApplicationLockBlocksWriteBackupAndRestore()
    {
        using var files = new TemporaryWallet();
        files.Database.InitializeNew();
        var backup = files.PathFor("snapshot.db");
        files.Database.CreateBackup(backup);
        using (File.Open(files.DatabasePath + ".cim-lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => files.Database.RestoreBackup(backup));
            Assert.Throws<IOException>(() => files.Database.CreateBackup(files.PathFor("blocked.db")));
            Assert.Throws<IOException>(() => files.Service.InsertCoin(new Coin(0, "SYN", 1m, 1m, 0m)));
        }

        Assert.Empty(files.Service.GetAllCoins());
        Assert.False(File.Exists(files.PathFor("blocked.db")));
    }

    private static (int, string?, decimal, decimal?, decimal) Values(Coin position) =>
        (position.Id, position.Symbol, position.Quantity, position.AmountInvested, position.TargetProfitPrice);
}
