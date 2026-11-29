using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Services.Goals;
using CryptoInvestmentManagement.Tests.History;
using CryptoInvestmentManagement.Tests.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Storage;

public sealed class WalletFeatureMigrationTests
{
    private const decimal Exact = 9007199254740993.123456789m;

    [Fact]
    public void MigratesV3PositiveTargetsExactlyOnceAndPreservesIdentifiersAndTheOldBackup()
    {
        using var files = new TemporaryWallet();
        var oldPath = files.PathFor("v3-backup.db");
        WalletAssetMigrationTests.CreatePrevious(oldPath, 3);
        using (var connection = TemporaryWallet.Open(oldPath))
            TemporaryWallet.Execute(connection, """
                INSERT INTO TB_CRYPTO_COINS (Id, Symbol, Quantity, AmountInvested, TargetProfitPrice)
                VALUES (12, 'BTC', '0.05', '4000', '6000'),
                       (13, 'EXACT', '1', '2', '9007199254740993.123456789'),
                       (14, 'ZERO', '1', '2', '0');
                """);
        var fingerprint = TemporaryWallet.Fingerprint(oldPath);
        File.Copy(oldPath, files.DatabasePath);
        using (var readOnly = TemporaryWallet.Open(files.DatabasePath, SqliteOpenMode.ReadOnly))
        using (var transaction = readOnly.BeginTransaction(deferred: true))
        using (var command = readOnly.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT COUNT(*) FROM TB_CRYPTO_COINS";
            Assert.Equal(4L, command.ExecuteScalar());
            Assert.Throws<SqliteException>(files.Database.ValidateOrUpgrade);
        }
        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(files.DatabasePath));

        files.Database.ValidateOrUpgrade();
        var store = new GoalStore(files.Database);
        var migrated = store.GetAll();
        files.Database.ValidateOrUpgrade();
        files.Database.InitializeNew();
        Assert.Equal(migrated.ToArray(), store.GetAll().ToArray());
        Assert.Equal(2, migrated.Count);
        Assert.Equal(Exact, Assert.Single(migrated, goal => goal.Definition.PositionId == 13).Definition.Desired);
        Assert.Equal(-0.012345678m, files.Service.GetCoinById(7)!.TargetProfitPrice);
        Assert.Equal(0m, files.Service.GetCoinById(14)!.TargetProfitPrice);

        using var network = new MarketTestContext();
        var now = network.Clock.GetUtcNow();
        network.Cache.Save([new("BTC", "BTCUSD", 120000m, now, now)]);
        var market = network.Service(_ => throw new InvalidOperationException("Unexpected network."), out var requests);
        var portfolio = new PortfolioService(files.Service, market).Load();
        var btcGoal = Assert.Single(migrated, goal => goal.Definition.PositionId == 12);
        var evaluated = Assert.Single(FinancialGoalService.Evaluate([btcGoal], portfolio));
        Assert.Equal(6000m, evaluated.Desired);
        Assert.Equal(6000m, evaluated.Current);
        Assert.Equal(GoalType.PositionValue, btcGoal.Definition.Type);
        Assert.Equal(GoalState.Achieved, evaluated.State);
        var row = Assert.Single(portfolio.Summary.Positions, position => position.Id == 12);
        Assert.Equal(2000m, row.UnrealizedProfit);
        Assert.Equal(50m, row.ReturnPercentage);
        Assert.Empty(requests.Requests);
        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(oldPath));

        using var current = TemporaryWallet.Open(files.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(4L, TemporaryWallet.Scalar(current, "PRAGMA user_version"));
        Assert.Equal(0L, TemporaryWallet.Scalar(current, "SELECT COUNT(*) FROM pragma_foreign_key_check"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoresV3IntoNewOrExistingWalletAndGeneratesOnlyItsLegacyGoals(bool existing)
    {
        using var fixture = new HistoryFixture();
        using var newDestination = new TemporaryWallet();
        var old = fixture.Wallet.PathFor("v3.db");
        WalletAssetMigrationTests.CreatePrevious(old, 3);
        using (var connection = TemporaryWallet.Open(old))
            TemporaryWallet.Execute(connection, "UPDATE TB_CRYPTO_COINS SET TargetProfitPrice = '42.123456789012345678' WHERE Id = 7");
        var fingerprint = TemporaryWallet.Fingerprint(old);
        if (existing)
        {
            fixture.Toggle(true);
            fixture.Insert("OTHER", 1m, 2m, 3m);
            fixture.Portfolio().Load();
            new GoalStore(fixture.Wallet.Database).Create(new(GoalType.PortfolioReturn, 0m));
        }

        var destination = existing ? fixture.Wallet : newDestination;
        destination.Database.RestoreBackup(old);
        destination.Database.ValidateCurrent();
        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(old));
        var position = Assert.Single(destination.Service.GetAllCoins());
        Assert.Equal(7, position.Id);
        var linked = Assert.Single(new GoalStore(destination.Database).GetAll());
        Assert.True(linked.IsLegacy);
        Assert.Equal(position.TargetProfitPrice, linked.Definition.Desired);
        Assert.Equal(42.123456789012345678m, linked.Definition.Desired);
        Assert.Empty(new HistoryStore(destination.Database).GetSummaries());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void V4BackupAndRestoreRoundTripGoalsOrphansHistoryDetailsAndStableIds(bool existing)
    {
        using var source = new HistoryFixture();
        using var destination = new TemporaryWallet();
        source.Toggle(true);
        var deleted = source.Insert("BTC", 1m, 4m, Exact);
        source.Cache("BTC", 5m);
        source.Portfolio().Load();
        source.Clock.Advance(TimeSpan.FromDays(1));
        source.Wallet.Service.DeleteCoin(deleted.Id);
        var notes = new GoalStore(source.Wallet.Database).Create(new(GoalType.PortfolioValue, Exact, Name: "Restored goal"));
        source.Portfolio().Load();
        var sourceHash = TemporaryWallet.Fingerprint(source.Wallet.DatabasePath);
        var backup = source.Wallet.PathFor("v4.db");
        source.Wallet.Database.CreateBackup(backup);
        Assert.Equal(sourceHash, TemporaryWallet.Fingerprint(source.Wallet.DatabasePath));
        var backupHash = TemporaryWallet.Fingerprint(backup);
        if (existing)
        {
            destination.Database.InitializeNew();
            destination.Service.InsertCoin(new Coin(0, "PREVIOUS", 1m, 1m, 10m));
        }

        destination.Database.RestoreBackup(backup);
        destination.Database.ValidateCurrent();
        destination.Database.RestoreBackup(backup);
        var restored = new GoalStore(destination.Database);
        Assert.Equal(new GoalStore(source.Wallet.Database).GetAll().ToArray(), restored.GetAll().ToArray());
        Assert.Equal(notes, restored.Get(notes.Id));
        Assert.Equal(deleted.Id, Assert.Single(restored.GetAll(), goal => goal.IsLegacy).Definition.PositionId);
        Assert.Empty(destination.Service.GetAllCoins());
        Assert.Equal(backupHash, TemporaryWallet.Fingerprint(backup));

        var original = source.Store.GetSnapshots();
        var roundTripped = new HistoryStore(destination.Database).GetSnapshots();
        Assert.Equal(2, roundTripped.Count);
        Assert.Equal(original.Select(row => row.Summary), roundTripped.Select(row => row.Summary));
        Assert.Equal(original[0].Positions.ToArray(), roundTripped[0].Positions.ToArray());
        Assert.Equal(deleted.Id, Assert.Single(roundTripped[0].Positions).PositionId);
        Assert.Empty(roundTripped[1].Positions);
        var future = new Coin(0, "BTC", 1m, 1m, 0m);
        destination.Service.InsertCoin(future);
        Assert.True(future.Id > deleted.Id);
    }

    [Fact]
    public void LegacyImportExpandsPositiveTargetsButPreservesZeroAndNegativeData()
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("v0.db");
        using (var connection = TemporaryWallet.CreateLegacy(path))
            TemporaryWallet.Execute(connection, """
                INSERT INTO TB_CRYPTO_COINS VALUES (7, 'POS', 1, 1, 6000),
                   (8, 'ZERO', 1, 1, 0), (9, 'NEG', 1, 1, -0.5);
                """);
        var before = TemporaryWallet.Fingerprint(path);
        files.Database.ImportLegacy(path);
        Assert.Equal(before, TemporaryWallet.Fingerprint(path));
        Assert.Equal(-0.5m, files.Service.GetCoinById(9)!.TargetProfitPrice);
        Assert.Equal(0m, files.Service.GetCoinById(8)!.TargetProfitPrice);
        var goal = Assert.Single(new GoalStore(files.Database).GetAll());
        Assert.Equal(7, goal.Definition.PositionId);
        Assert.Equal(6000m, goal.Definition.Desired);
    }
}
