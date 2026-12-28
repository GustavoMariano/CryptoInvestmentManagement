using System.Collections.Immutable;
using System.Text;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.Goals;
using CryptoInvestmentManagement.Services.Import;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Tests.History;
using CryptoInvestmentManagement.Tests.Storage;
using Microsoft.Data.Sqlite;
using Xunit;
using static CryptoInvestmentManagement.Tests.MarketData.MarketTestContext;

namespace CryptoInvestmentManagement.Tests.Import;

public sealed class ImportApplyTests
{
    private static readonly DateTimeOffset Start = new(2047, 2, 3, 0, 0, 0, TimeSpan.Zero);
    private static readonly LocalImportEvidence Proof = new("synthetic-local");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void V4MigrationRequiresReadableBackupAndPreservesDataAndPreferences()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        var position = fixture.Insert("X", 2, 11, 21);
        fixture.Portfolio().Load();
        var goals = new GoalStore(fixture.Wallet.Database).GetAll().ToArray();
        var history = Assert.Single(fixture.Store.GetSnapshots());
        var preferences = TemporaryWallet.Fingerprint(fixture.Wallet.PathFor("settings.json"));
        MarkV4(fixture.Wallet);
        var original = TemporaryWallet.Fingerprint(fixture.Wallet.DatabasePath);
        File.WriteAllText(fixture.Wallet.Database.AutomaticBackupDirectory, "synthetic blocker");

        Assert.ThrowsAny<IOException>(fixture.Wallet.Database.ValidateOrUpgrade);
        Assert.Equal(original, TemporaryWallet.Fingerprint(fixture.Wallet.DatabasePath));
        File.Delete(fixture.Wallet.Database.AutomaticBackupDirectory);
        fixture.Wallet.Database.ValidateOrUpgrade();
        fixture.Wallet.Database.ValidateOrUpgrade();
        var backup = Assert.Single(Directory.GetFiles(fixture.Wallet.Database.AutomaticBackupDirectory));
        var info = fixture.Wallet.Database.InspectBackup(backup);
        Assert.Equal(4, info.SchemaVersion);
        Assert.Equal(1, info.GoalCount);
        Assert.Equal(1, info.HistoryCount);
        Assert.Equal(goals, new GoalStore(fixture.Wallet.Database).GetAll().ToArray());
        Assert.Equal(history.Summary, Assert.Single(fixture.Store.GetSnapshots()).Summary);
        Assert.Equal(position.Id, Assert.Single(fixture.Wallet.Service.GetAllCoins()).Id);
        Assert.Equal(preferences, TemporaryWallet.Fingerprint(fixture.Wallet.PathFor("settings.json")));
        fixture.Wallet.Database.ValidateCurrent();
        using var restored = new TemporaryWallet();
        restored.Database.RestoreBackupToNewWallet(backup);
        restored.Database.ValidateCurrent();
        Assert.Equal(position.Id, Assert.Single(restored.Service.GetAllCoins()).Id);
        Assert.Equal(goals, new GoalStore(restored.Database).GetAll().ToArray());
        Assert.Equal(history.Summary, Assert.Single(new HistoryStore(restored.Database).GetSummaries()));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public async Task UpgradeAndRestoreDiscardLegacyTablesAndPreserveWallet(int priorVersion)
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        var (service, market) = Services(fixture);
        var first = await PrepareCsv(service, "\nsynthetic,2047-02-03 01:00:00,Spot,Transaction Buy,ASSET,2,\n" +
            "synthetic,2047-02-03 01:00:00,Spot,Transaction Spend,USD,-20,");
        AssertApplied(service.ApplyAutomatically(first, Token));
        var corrected = await PrepareCsv(service, "\nsynthetic,2047-02-03 01:00:00,Spot,Transaction Buy,ASSET,2,\n" +
            "synthetic,2047-02-03 01:00:00,Spot,Transaction Spend,USD,-24,");
        AssertApplied(service.ApplyAutomatically(corrected, Token));
        var position = Assert.Single(fixture.Wallet.Service.GetAllCoins());
        var goal = new GoalStore(fixture.Wallet.Database).Create(new(GoalType.PositionValue, 40, PositionId: position.Id));
        var quote = new ManualUsdQuote(15m, fixture.Clock.GetUtcNow(), "synthetic valuation");
        new AssetQuoteService(fixture.Wallet.Database, market).SetManual("ASSET", quote, [position.Id]);
        fixture.Portfolio(market).Load();
        var history = Assert.Single(fixture.Store.GetSnapshots());
        using (var connection = TemporaryWallet.Open(fixture.Wallet.DatabasePath))
        {
            RemoveV8Schema(connection);
            if (priorVersion < 7)
            {
                CreateLegacyImportTables(connection);
                TemporaryWallet.Execute(connection, """
                INSERT INTO TB_IMPORT_BATCHES VALUES
                    (1, '00000000000000000000000000000001', printf('%064d', 1), 'Spot', 1, 2, 3, 3, NULL),
                    (2, '00000000000000000000000000000002', printf('%064d', 2), 'Spot', 1, 2, 3, 4, '00000000000000000000000000000001');
                INSERT INTO TB_IMPORT_ACTIONS SELECT Id, 'ASSET', 1, 1 FROM TB_IMPORT_BATCHES;
                INSERT INTO TB_IMPORT_POSITION_IDS SELECT Id, 'ASSET', 1 FROM TB_IMPORT_BATCHES;
                """);
            }
            if (priorVersion == 5)
                MarkPreviousVersion(connection, 5);
            else
                TemporaryWallet.Execute(connection, $"PRAGMA user_version = {priorVersion}");
        }
        var original = new WalletImportSnapshotReader(fixture.Wallet.Database).Read(Token);
        var old = fixture.Wallet.PathFor("legacy-original.db");
        fixture.Wallet.Database.CreateBackup(old);
        var fingerprint = TemporaryWallet.Fingerprint(old);
        var backupInfo = fixture.Wallet.Database.InspectBackup(old);
        Assert.Equal(priorVersion, backupInfo.SchemaVersion);

        fixture.Wallet.Database.ValidateOrUpgrade();
        var v7 = new WalletImportSnapshotReader(fixture.Wallet.Database).Read(Token);
        Assert.Equal(original.Positions.ToArray(), v7.Positions.ToArray());
        Assert.Equal(goal, Assert.Single(v7.Goals));
        Assert.Equal(quote, Assert.Single(v7.QuoteSettings).ManualQuote);
        Assert.Equal(history.Summary, Assert.Single(fixture.Store.GetSnapshots()).Summary);
        var migrationBackup = Assert.Single(Directory.GetFiles(fixture.Wallet.Database.AutomaticBackupDirectory, "pre-v8-*.db"));
        Assert.Equal(fingerprint, TemporaryWallet.Fingerprint(old));
        Assert.Equal(backupInfo, fixture.Wallet.Database.InspectBackup(migrationBackup));
        if (priorVersion < 7)
        {
            using var preserved = TemporaryWallet.Open(migrationBackup);
            Assert.Equal(2L, TemporaryWallet.Scalar(preserved, "SELECT COUNT(*) FROM TB_IMPORT_BATCHES"));
        }
        AssertV8(fixture.Wallet.DatabasePath);

        using var destination = new TemporaryWallet();
        destination.Database.RestoreBackupToNewWallet(old);
        destination.Database.ValidateCurrent();
        var restored = new WalletImportSnapshotReader(destination.Database).Read(Token);
        Assert.Equal(original.Positions.ToArray(), restored.Positions.ToArray());
        Assert.Equal(quote, Assert.Single(restored.QuoteSettings).ManualQuote);
        AssertV8(destination.DatabasePath);
        var roundTrip = destination.PathFor("v8-roundtrip.db");
        destination.Database.CreateBackup(roundTrip);
        destination.Database.RestoreBackup(roundTrip);
        AssertV8(destination.DatabasePath);

        AssertApplied(service.ApplyAutomatically(first, Token));
        Assert.Equal(20m, Assert.Single(fixture.Wallet.Service.GetAllCoins()).AmountInvested);
        AssertV8(fixture.Wallet.DatabasePath);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    public void UpgradeRollsBackWhenAReaderPreventsCommit(int priorVersion)
    {
        using var fixture = new TemporaryWallet();
        fixture.Database.InitializeNew();
        using (var setup = TemporaryWallet.Open(fixture.DatabasePath))
        {
            TemporaryWallet.Execute(setup, $"PRAGMA journal_mode = DELETE; PRAGMA user_version = {priorVersion};");
            RemoveV8Schema(setup);
            if (priorVersion == 6)
                CreateLegacyImportTables(setup);
        }
        using (var blocker = TemporaryWallet.Open(fixture.DatabasePath))
        using (var transaction = blocker.BeginTransaction(deferred: true))
        {
            using var read = blocker.CreateCommand();
            read.Transaction = transaction;
            read.CommandText = "SELECT COUNT(*) FROM TB_CRYPTO_COINS";
            Assert.Equal(0L, read.ExecuteScalar());
            var failure = Assert.Throws<SqliteException>(() => fixture.Database.ValidateOrUpgrade());
            Assert.Equal(5, failure.SqliteErrorCode);
            var backup = Assert.Single(Directory.GetFiles(fixture.Database.AutomaticBackupDirectory, "pre-v8-*.db"));
            Assert.Equal(priorVersion, fixture.Database.InspectBackup(backup).SchemaVersion);
        }
        using (var restored = TemporaryWallet.Open(fixture.DatabasePath))
        {
            Assert.Equal((long)priorVersion, TemporaryWallet.Scalar(restored, "PRAGMA user_version"));
            Assert.Equal(0L, TemporaryWallet.Scalar(restored, "SELECT COUNT(*) FROM sqlite_schema WHERE name = 'TB_POSITION_ACQUISITION'"));
            Assert.Equal(priorVersion == 6 ? 3L : 0L,
                TemporaryWallet.Scalar(restored, "SELECT COUNT(*) FROM sqlite_schema WHERE name LIKE 'TB_IMPORT_%'"));
        }
        fixture.Database.ValidateOrUpgrade();
        AssertV8(fixture.DatabasePath);
    }

    [Fact]
    public async Task UnknownCapitalStillValuesThePortfolioAndRoundTripsHistoryInV7()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        var (service, market) = Services(fixture);
        var csv = await PrepareCsv(service, "\nsynthetic,2047-02-03 01:00:00,Spot,Deposit,ASSET,2,");
        AssertApplied(service.ApplyAutomatically(csv, Token));
        var coin = Assert.Single(fixture.Wallet.Service.GetAllCoins());
        Assert.Null(coin.AmountInvested);
        new AssetQuoteService(fixture.Wallet.Database, market).SetManual("ASSET", new(7, fixture.Clock.GetUtcNow(), "synthetic"), [coin.Id]);
        var goals = new GoalStore(fixture.Wallet.Database);
        var quantity = goals.Create(new(GoalType.AssetQuantity, 2m, AssetSymbol: "ASSET"));
        var average = goals.Create(new(GoalType.AssetAveragePrice, 2m, AssetSymbol: "ASSET"));
        var snapshot = fixture.Portfolio(market).Load();
        var value = Assert.Single(snapshot.Summary.Positions);
        Assert.Equal(14m, value.CurrentValue);
        Assert.Null(value.UnrealizedProfit);
        Assert.Null(value.ReturnPercentage);
        Assert.Null(value.AveragePurchaseValue);
        Assert.Null(snapshot.Summary.TotalInvested);
        var goalsResult = FinancialGoalService.Evaluate([quantity, average], snapshot);
        Assert.Equal(GoalState.Achieved, Assert.Single(goalsResult, item => item.Goal.Id == quantity.Id).State);
        Assert.Equal(GoalState.InsufficientData, Assert.Single(goalsResult, item => item.Goal.Id == average.Id).State);

        var backup = fixture.Wallet.PathFor("nullable-v7.db");
        fixture.Wallet.Database.CreateBackup(backup);
        using var restored = new TemporaryWallet();
        restored.Database.RestoreBackupToNewWallet(backup);
        Assert.Equal(8, restored.Database.InspectBackup(backup).SchemaVersion);
        Assert.Null(Assert.Single(restored.Service.GetAllCoins()).AmountInvested);
        var archived = Assert.Single(new HistoryStore(restored.Database).GetPositionSeries(coin.Id));
        Assert.Equal(14m, archived.Position.ValueUsd);
        Assert.Null(archived.Position.InvestedUsd);
        Assert.Null(archived.Position.ProfitUsd);
    }

    [Fact]
    public async Task AutomaticRemovalRequiresAnObservedClosureAndCanRemoveMultiplePositions()
    {
        using var fixture = new HistoryFixture();
        fixture.Insert("CLOSED", 1, 6);
        fixture.Insert("CLOSED", 2, 11);
        var incomplete = fixture.Insert("SHORT", 3, 10);
        var ambiguous = fixture.Insert("UNKNOWN", 5, 12);
        var (service, _) = Services(fixture);
        var csv = await PrepareCsv(service, """

            synthetic,2047-02-03 01:00:00,Spot,Deposit,CLOSED,2,
            synthetic,2047-02-03 01:00:00,Spot,Withdraw,SHORT,-1,
            synthetic,2047-02-03 01:00:00,Spot,Deposit,UNKNOWN,2,
            synthetic,2047-02-03 01:00:01,Spot,Withdraw,CLOSED,-2,
            synthetic,2047-02-03 01:00:01,Spot,Deposit,SHORT,1,
            synthetic,2047-02-03 01:00:01,Spot,Unclassified adjustment,UNKNOWN,-2,
            """);
        var result = service.ApplyAutomatically(csv, Token);
        AssertApplied(result);
        Assert.Equal(2, result.Counts!.Removed);
        Assert.Equal(2, Assert.Single(result.Assets).AffectedIds.Length);
        Assert.Equal(3m, fixture.Wallet.Service.GetCoinById(incomplete.Id)!.Quantity);
        Assert.Equal(5m, fixture.Wallet.Service.GetCoinById(ambiguous.Id)!.Quantity);
        Assert.Equal(ImportCommitStatus.NoChanges, service.ApplyAutomatically(csv, Token).Status);
    }

    [Fact]
    public async Task FailedAutomaticBatchRollsBackANullCostUpdateAndKeepsTheMandatoryBackup()
    {
        using var fixture = new HistoryFixture();
        var existing = fixture.Insert("A", 1, 8);
        using (var db = TemporaryWallet.Open(fixture.Wallet.DatabasePath))
            TemporaryWallet.Execute(db, "UPDATE sqlite_sequence SET seq = 2147483647 WHERE name = 'TB_CRYPTO_COINS'");
        var (service, _) = Services(fixture);
        var csv = await PrepareCsv(service, """
            synthetic,2047-02-03 01:00:00,Spot,Deposit,A,2,
            synthetic,2047-02-03 01:00:01,Spot,Deposit,Z,1,
            """);
        var result = service.ApplyAutomatically(csv, Token);
        Assert.Equal(ImportCommitStatus.FailedBeforeCommit, result.Status);
        Assert.IsType<SqliteException>(result.Cause);
        var unchanged = fixture.Wallet.Service.GetCoinById(existing.Id)!;
        Assert.Equal(8m, unchanged.AmountInvested);
        Assert.Equal(1m, unchanged.Quantity);
        var backup = Assert.Single(Directory.GetFiles(fixture.Wallet.Database.AutomaticBackupDirectory));
        Assert.Equal(1, fixture.Wallet.Database.InspectBackup(backup).PositionCount);
    }

    private static async Task<PreparedImport> PrepareCsv(ImportService service, string rows)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("User ID,Time,Account,Operation,Coin,Change,Remark\n" + rows.Trim()));
        return await service.PrepareAsync(stream, Token);
    }

    [Fact]
    public async Task AtomicConsolidationKeepsHistoricalIdsAndResumesHistoryAfterLocalReload()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        var survivor = fixture.Insert("DUP", 1, 5, 20);
        var removed = fixture.Insert("dup", 3, 12);
        var untouched = fixture.Insert("OTHER", 3, 18);
        var goals = new GoalStore(fixture.Wallet.Database);
        var move = goals.Create(new(GoalType.PositionProfit, 8, PositionId: removed.Id));
        var keep = goals.Create(new(GoalType.PositionReturn, 6, PositionId: removed.Id));
        var legacy = Assert.Single(goals.GetAll(), goal => goal.IsLegacy);
        var historyBefore = fixture.Portfolio().Load();
        var archived = Assert.Single(fixture.Store.GetSnapshots());
        fixture.Clock.Advance(TimeSpan.FromDays(1));
        var (service, market) = Services(fixture);
        var evidence = Evidence(new("DUP", 4, 24), new("NEW", 1, 7));
        var prepared = await Prepare(service, evidence, [new("DUP", 4, 24), new("NEW", 1, 7)]);
        var plan = service.Preview(prepared, new Dictionary<string, ImportAssetSelection>
        {
            ["DUP"] = new(ConfirmScopeMatch: true, SurvivorId: survivor.Id, GoalReviews:
                ImmutableDictionary<Guid, GoalReviewDecision>.Empty.Add(legacy.Id, GoalReviewDecision.KeepAssociation)
                    .Add(move.Id, GoalReviewDecision.MoveToSurvivor).Add(keep.Id, GoalReviewDecision.KeepAssociation)),
            ["NEW"] = new()
        }, Token);
        var approval = Approve(service, plan, evidence);
        var result = service.Apply(approval, evidence, cancellationToken: Token);
        AssertApplied(result);
        Assert.Equal(2, result.Assets.Length);
        Assert.NotNull(result.Portfolio);
        Assert.Null(result.Portfolio!.HistoryRecording);
        Assert.Single(fixture.Store.GetSnapshots());
        Assert.False(fixture.Portfolio(market).IsCurrent(historyBefore));
        var consolidation = Assert.Single(result.Assets, asset => asset.Symbol == "DUP");
        Assert.Equal([survivor.Id, removed.Id], consolidation.AffectedIds);
        Assert.Equal(survivor.Id, consolidation.SurvivingId);
        Assert.Null(fixture.Wallet.Service.GetCoinById(removed.Id));
        Assert.Equal(4, fixture.Wallet.Service.GetCoinById(survivor.Id)!.Quantity);
        Assert.Equal(20, fixture.Wallet.Service.GetCoinById(survivor.Id)!.TargetProfitPrice);
        Assert.Equal(18, fixture.Wallet.Service.GetCoinById(untouched.Id)!.AmountInvested);
        Assert.Equal(survivor.Id, goals.Get(move.Id)!.Definition.PositionId);
        Assert.Equal(removed.Id, goals.Get(keep.Id)!.Definition.PositionId);
        Assert.Equal(legacy, goals.Get(legacy.Id));
        var prior = Assert.Single(fixture.Store.GetSnapshots());
        Assert.Equal(archived.Positions.ToArray(), prior.Positions.ToArray());
        Assert.Contains(prior.Positions, position => position.PositionId == removed.Id);
        Assert.Equal(3, fixture.Wallet.Database.InspectBackup(result.BackupPath!).PositionCount);
        fixture.Portfolio(market).Load();
        Assert.Equal(2, fixture.Store.GetSnapshots().Count);

        var reread = new ImportService(new WalletImportSnapshotReader(fixture.Wallet.Database), market);
        var replay = reread.Apply(approval, evidence, cancellationToken: Token);
        Assert.Equal(ImportCommitStatus.Rejected, replay.Status);
        Assert.Single(Directory.GetFiles(fixture.Wallet.Database.AutomaticBackupDirectory));
    }

    [Fact]
    public async Task MidBatchConstraintFailureRollsBackAnEarlierPositionChangeAndKeepsBackup()
    {
        using var fixture = new HistoryFixture();
        var existing = fixture.Insert("A", 1, 8);
        using (var db = TemporaryWallet.Open(fixture.Wallet.DatabasePath))
            TemporaryWallet.Execute(db, "UPDATE sqlite_sequence SET seq = 2147483647 WHERE name = 'TB_CRYPTO_COINS'");
        var (service, _) = Services(fixture);
        var evidence = Evidence(new("A", 2, 14), new("Z", 1, 5));
        var approval = Approve(service, await Plan(service, evidence, [new("A", 2, 14), new("Z", 1, 5)],
            ("A", new(ConfirmScopeMatch: true)), ("Z", new())), evidence);
        var result = service.Apply(approval, evidence, cancellationToken: Token);
        Assert.Equal(ImportCommitStatus.FailedBeforeCommit, result.Status);
        Assert.IsType<SqliteException>(result.Cause);
        Assert.Equal(1m, fixture.Wallet.Service.GetCoinById(existing.Id)!.Quantity);
        Assert.Empty(new AssetQuoteService(fixture.Wallet.Database, Services(fixture).Market).ReadAll());
        var backup = Assert.Single(Directory.GetFiles(fixture.Wallet.Database.AutomaticBackupDirectory));
        fixture.Wallet.Database.ValidateBackup(backup);
    }

    [Fact]
    public async Task ASeparatelyConfirmedExitRetainsItsGoalsAndHistoricalId()
    {
        using var fixture = new HistoryFixture();
        var position = fixture.Insert("EXIT", 2, 10, 25);
        fixture.Toggle(true);
        fixture.Portfolio().Load();
        var goals = new GoalStore(fixture.Wallet.Database);
        var original = Assert.Single(goals.GetAll());
        var (service, _) = Services(fixture);
        var evidence = new PositionReconstructionEvidence(new Dictionary<InventoryKey, InventoryCoverage>
        {
            [new("Spot", "EXIT")] = new(Proof, new InventoryOpening(Start, 2, 10, Proof))
        });
        const string csv = "User ID,Time,Account,Operation,Coin,Change,Remark\nsynthetic,2047-02-03 00:00:01,Spot,Withdraw,EXIT,-2,";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var prepared = await service.PrepareAsync(stream, new(TimeZoneInfo.Utc, Start, Start.AddDays(1), BinanceCsvCoverage.Partial),
            evidence, cancellationToken: Token);
        var plan = service.Preview(prepared, Choices(("EXIT", new(ConfirmScopeMatch: true))), Token);
        var confirmation = service.Confirm(plan, new(plan.Id, true, [position.Id]), evidence, cancellationToken: Token);
        Assert.Equal(ImportApprovalStatus.Approved, confirmation.Status);
        var result = service.Apply(confirmation.Approval!, evidence, cancellationToken: Token);
        AssertApplied(result);
        Assert.Equal(ImportWriteAction.Remove, Assert.Single(result.Assets).Action);
        Assert.Equal([position.Id], Assert.Single(result.Assets).AffectedIds);
        Assert.Empty(fixture.Wallet.Service.GetAllCoins());
        Assert.Equal(original, Assert.Single(goals.GetAll()));
        Assert.Equal(position.Id, Assert.Single(fixture.Store.GetPositionSeries(position.Id)).Position.PositionId);
        fixture.Wallet.Database.ValidateCurrent();
    }

    [Fact]
    public async Task BackupFailureAndBusyCommitLeaveTheWalletUnchangedAndRetryCanCommit()
    {
        using var fixture = new HistoryFixture();
        var (service, _) = Services(fixture);
        var evidence = Evidence(new Position("ADD", 2, 14));
        var approval = Approve(service, await Plan(service, evidence, [new("ADD", 2, 14)], ("ADD", new())), evidence);
        var before = TemporaryWallet.Fingerprint(fixture.Wallet.DatabasePath);
        File.WriteAllText(fixture.Wallet.Database.AutomaticBackupDirectory, "synthetic blocker");
        Assert.Equal(ImportCommitStatus.FailedBeforeCommit, service.Apply(approval, evidence, cancellationToken: Token).Status);
        Assert.Equal(before, TemporaryWallet.Fingerprint(fixture.Wallet.DatabasePath));
        File.Delete(fixture.Wallet.Database.AutomaticBackupDirectory);

        using (var reader = TemporaryWallet.Open(fixture.Wallet.DatabasePath, SqliteOpenMode.ReadOnly))
        using (var tx = reader.BeginTransaction(deferred: true))
        using (var select = reader.CreateCommand())
        {
            select.Transaction = tx;
            select.CommandText = "SELECT COUNT(*) FROM TB_CRYPTO_COINS";
            Assert.Equal(0L, select.ExecuteScalar());
            var failed = service.Apply(approval, evidence, cancellationToken: Token);
            Assert.Equal(ImportCommitStatus.FailedBeforeCommit, failed.Status);
            Assert.IsType<SqliteException>(failed.Cause);
        }
        Assert.Equal(before, TemporaryWallet.Fingerprint(fixture.Wallet.DatabasePath));
        AssertApplied(service.Apply(approval, evidence, cancellationToken: Token));
        Assert.Equal(2, Directory.GetFiles(fixture.Wallet.Database.AutomaticBackupDirectory).Length);
    }

    [Fact]
    public async Task ConcurrentAppliesCanCommitOnlyOnceAndRejectStaleApproval()
    {
        using var fixture = new HistoryFixture();
        var (service, _) = Services(fixture);
        var evidence = Evidence(new Position("NEW", 1, 5));
        var approval = Approve(service, await Plan(service, evidence, [new("NEW", 1, 5)], ("NEW", new())), evidence);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ImportCommitResult> ApplyAsync() => Task.Run(async () =>
        {
            await start.Task.WaitAsync(Token);
            return service.Apply(approval, evidence, cancellationToken: Token);
        }, Token);
        var attempts = new[] { ApplyAsync(), ApplyAsync() };
        start.SetResult();
        var results = await Task.WhenAll(attempts);
        Assert.Single(results, result => result.Status == ImportCommitStatus.Applied);
        Assert.Single(fixture.Wallet.Service.GetAllCoins());
        Assert.Equal(ImportCommitStatus.Rejected, service.Apply(approval, evidence, cancellationToken: Token).Status);
        Assert.Single(Directory.GetFiles(fixture.Wallet.Database.AutomaticBackupDirectory));
    }

    [Fact]
    public async Task StaleGoalsChangedEvidenceAndCancellationCannotWriteOrCreateBackup()
    {
        using var fixture = new HistoryFixture();
        var (service, _) = Services(fixture);
        var evidence = Evidence(new Position("NEW", 1, 5));
        var approval = Approve(service, await Plan(service, evidence, [new("NEW", 1, 5)], ("NEW", new())), evidence);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await cancel.CancelAsync();
        Assert.Equal(ImportCommitStatus.Cancelled, service.Apply(approval, evidence, cancellationToken: cancel.Token).Status);
        var altered = Evidence(new Position("NEW", 1, 6));
        Assert.Equal(ImportApprovalStatus.EvidenceChanged, service.Apply(approval, altered, cancellationToken: Token).Rejection);
        new GoalStore(fixture.Wallet.Database).Create(new(GoalType.PortfolioProfit, 24));
        Assert.Equal(ImportApprovalStatus.WalletChanged, service.Apply(approval, evidence, cancellationToken: Token).Rejection);
        Assert.False(Directory.Exists(fixture.Wallet.Database.AutomaticBackupDirectory));
    }

    [Fact]
    public async Task SameCsvRebuildsPositionsAfterManualEditsAndDeletions()
    {
        using var fixture = new HistoryFixture();
        var (service, _) = Services(fixture);
        var prepared = await PrepareCsv(service, "\nsynthetic,2047-02-03 01:00:00,Spot,Deposit,A,2,\n" +
            "synthetic,2047-02-03 01:00:01,Spot,Deposit,B,3,");
        var path = fixture.Wallet.DatabasePath;
        AssertApplied(service.ApplyAutomatically(prepared, Token));
        Assert.Equal(ImportCommitStatus.NoChanges, service.ApplyAutomatically(prepared, Token).Status);
        using (var connection = TemporaryWallet.Open(path))
            TemporaryWallet.Execute(connection, "UPDATE TB_CRYPTO_COINS SET Quantity = '1', AmountInvested = '5' WHERE Symbol = 'A'; DELETE FROM TB_CRYPTO_COINS WHERE Symbol = 'B';");
        AssertApplied(service.ApplyAutomatically(prepared, Token));
        Assert.Equal(new decimal[] { 2m, 3m }, fixture.Wallet.Service.GetAllCoins().OrderBy(coin => coin.Symbol).Select(coin => coin.Quantity));
        using (var connection = TemporaryWallet.Open(path))
            TemporaryWallet.Execute(connection, "DELETE FROM TB_CRYPTO_COINS;");
        AssertApplied(service.ApplyAutomatically(prepared, Token));
        Assert.Equal(2, fixture.Wallet.Service.GetAllCoins().Count());
        AssertV8(fixture.Wallet.DatabasePath);
    }

    [Fact]
    public async Task ManualModeSkipsProviderRequestsAndAllowsLocalValuationGoalsAndHistory()
    {
        using var fixture = new HistoryFixture();
        fixture.Toggle(true);
        var first = fixture.Insert("MAN", 2, 10);
        var second = fixture.Insert("man", 1, 5);
        fixture.Insert("AUTO", 1, 5);
        fixture.Cache("MAN", 99);
        var market = fixture.Network.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(Market("MANUSD", "MAN", "USD"))
            : throw new InvalidOperationException("The only supported symbol is manual."), out var handler);
        var settings = new AssetQuoteService(fixture.Wallet.Database, market);
        Assert.Throws<UnauthorizedAccessException>(() => settings.SetManual("MAN", null, [first.Id]));
        settings.SetManual("MAN", null, [first.Id, second.Id]);
        var service = fixture.Portfolio(market);
        var unavailable = service.Load(recordHistory: false);
        Assert.Equal(99m, unavailable.Market.ForSymbol("MAN").PriceUsd);
        var manual = new ManualUsdQuote(8.123456789012345678m, fixture.Clock.GetUtcNow(), "local synthetic quote");
        settings.SetManual("MAN", manual, [first.Id, second.Id]);
        Assert.False(service.IsCurrent(unavailable));
        var local = service.Load(recordHistory: false);
        Assert.False(local.Market.CanUseApiFeatures("man"));
        Assert.True(local.Market.CanUseApiFeatures("AUTO"));
        Assert.Equal(manual.PriceUsd, local.Market.ForSymbol("MAN").PriceUsd);
        var tracked = new GoalStore(fixture.Wallet.Database).Create(new(GoalType.AssetQuote, 9, AssetSymbol: "MAN"));
        Assert.Equal(manual.PriceUsd, Assert.Single(FinancialGoalService.Evaluate([tracked], local)).Current);
        var refreshed = await service.RefreshAsync(local, Token);
        Assert.Equal(CatalogPath, Assert.Single(handler.Requests).AbsolutePath);
        Assert.Equal(manual.PriceUsd, refreshed.Market.ForSymbol("MAN").PriceUsd);
        var record = Assert.Single(fixture.Store.GetPositionSeries(first.Id)).Position;
        Assert.Equal("Manual", record.Source);
        Assert.Equal(manual.Source, record.ManualQuoteSource);
        Assert.Equal(manual.PriceUsd, record.QuoteUsd);
        var copy = fixture.Wallet.PathFor("history-manual.db");
        fixture.Wallet.Database.CreateBackup(copy);
        using var restored = new TemporaryWallet();
        restored.Database.RestoreBackupToNewWallet(copy);
        Assert.Equal(record, Assert.Single(new HistoryStore(restored.Database).GetPositionSeries(first.Id)).Position);
        Assert.Throws<UnauthorizedAccessException>(() => settings.ReactivateAutomatic("MAN", [first.Id, second.Id], confirmed: false));
        Assert.Throws<InvalidOperationException>(() => settings.ReactivateAutomatic("AUTO",
            [Assert.Single(refreshed.Summary.Positions, row => row.Symbol == "AUTO").Id], confirmed: true));
        Assert.Equal(AssetQuoteMode.Automatic, settings.ReactivateAutomatic("MAN", [first.Id, second.Id], confirmed: true).Mode);
        Assert.False(service.IsCurrent(refreshed));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task V7BackupRestoreRetainsManualSettingsAndPreImportBackupRestoresOldState()
    {
        using var fixture = new HistoryFixture();
        var (service, market) = Services(fixture);
        var evidence = Evidence(new Position("NEW", 1, 4));
        var approval = Approve(service, await Plan(service, evidence, [new("NEW", 1, 4)], ("NEW", new())), evidence);
        var committed = service.Apply(approval, evidence, cancellationToken: Token);
        AssertApplied(committed);
        var id = Assert.Single(committed.Assets).SurvivingId!.Value;
        var manual = new ManualUsdQuote(5.5m, fixture.Clock.GetUtcNow(), "local synthetic quote");
        new AssetQuoteService(fixture.Wallet.Database, market).SetManual("NEW", manual, [id]);
        var backup = fixture.Wallet.PathFor("roundtrip.db");
        fixture.Wallet.Database.CreateBackup(backup);
        Assert.Equal(1, fixture.Wallet.Database.InspectBackup(backup).ManualAssetCount);
        using var destination = new TemporaryWallet();
        destination.Database.InitializeNew();
        destination.Database.RestoreBackup(backup);
        var read = new WalletImportSnapshotReader(destination.Database).Read(Token);
        Assert.Equal(id, Assert.Single(read.Positions).Id);
        Assert.Equal(manual, Assert.Single(read.QuoteSettings).ManualQuote);
        destination.Database.RestoreBackup(committed.BackupPath!);
        var reverted = new WalletImportSnapshotReader(destination.Database).Read(Token);
        Assert.Empty(reverted.Positions);
        Assert.Empty(reverted.QuoteSettings);
        Assert.True(File.Exists(committed.BackupPath));
    }

    private static void AssertV8(string path)
    {
        using var connection = TemporaryWallet.Open(path);
        Assert.Equal(8L, TemporaryWallet.Scalar(connection, "PRAGMA user_version"));
        Assert.Equal("ok", TemporaryWallet.Scalar(connection, "PRAGMA integrity_check"));
        Assert.Null(TemporaryWallet.Scalar(connection, "PRAGMA foreign_key_check"));
        Assert.Equal(0L, TemporaryWallet.Scalar(connection, """
            SELECT COUNT(*) FROM sqlite_schema WHERE name LIKE 'TB_IMPORT_%' OR name LIKE 'IX_IMPORT_%'
            """));
    }

    private static void CreateLegacyImportTables(SqliteConnection connection) =>
        TemporaryWallet.Execute(connection, """
            CREATE TABLE TB_IMPORT_BATCHES (
                Sequence INTEGER PRIMARY KEY CHECK(Sequence > 0),
                Id TEXT NOT NULL UNIQUE CHECK(length(Id) = 32 AND Id NOT GLOB '*[^0-9a-f]*'),
                Digest TEXT NOT NULL CHECK(length(Digest) = 64 AND Digest NOT GLOB '*[^0-9A-F]*'),
                Scope TEXT NOT NULL CHECK(Scope = 'Spot'),
                StartUtcTicks INTEGER NOT NULL CHECK(StartUtcTicks BETWEEN 0 AND 3155378975999999999),
                EndUtcTicks INTEGER NOT NULL CHECK(EndUtcTicks BETWEEN StartUtcTicks AND 3155378975999999999),
                RulesVersion INTEGER NOT NULL CHECK(RulesVersion > 0),
                CommittedUtcTicks INTEGER NOT NULL CHECK(CommittedUtcTicks BETWEEN 1 AND 3155378975999999999),
                CorrectsBatch TEXT REFERENCES TB_IMPORT_BATCHES(Id),
                CHECK(CorrectsBatch IS NULL OR CorrectsBatch <> Id)
            ) STRICT;
            CREATE TABLE TB_IMPORT_ACTIONS (
                BatchId TEXT NOT NULL REFERENCES TB_IMPORT_BATCHES(Id),
                Symbol TEXT NOT NULL CHECK(length(Symbol) BETWEEN 1 AND 128),
                Action INTEGER NOT NULL CHECK(Action BETWEEN 1 AND 4),
                SurvivingId INTEGER CHECK(SurvivingId BETWEEN 1 AND 2147483647),
                CHECK((Action = 4) = (SurvivingId IS NULL)),
                PRIMARY KEY(BatchId, Symbol)
            ) STRICT;
            CREATE INDEX IX_IMPORT_ACTIONS_Symbol ON TB_IMPORT_ACTIONS (Symbol, BatchId);
            CREATE TABLE TB_IMPORT_POSITION_IDS (
                BatchId TEXT NOT NULL,
                Symbol TEXT NOT NULL,
                PositionId INTEGER NOT NULL CHECK(PositionId BETWEEN 1 AND 2147483647),
                PRIMARY KEY(BatchId, Symbol, PositionId),
                FOREIGN KEY(BatchId, Symbol) REFERENCES TB_IMPORT_ACTIONS(BatchId, Symbol)
            ) STRICT;
            """);

    private static void RemoveV8Schema(SqliteConnection connection) => TemporaryWallet.Execute(connection,
        "DROP TRIGGER TR_POSITION_ACQUISITION_EDIT; DROP TABLE TB_POSITION_ACQUISITION;");

    private static void MarkV4(TemporaryWallet wallet)
    {
        using var connection = TemporaryWallet.Open(wallet.DatabasePath);
        RemoveV8Schema(connection);
        TemporaryWallet.Execute(connection, """
            DROP TABLE TB_HISTORY_MANUAL_QUOTES;
            DROP TABLE TB_ASSET_QUOTE_SETTINGS;
            """);
        MarkPreviousVersion(connection, 4);
    }

    private static void MarkPreviousVersion(SqliteConnection connection, int version)
    {
        // This fixture contains only non-null amounts. Older wallets used the same record encoding,
        // with an additional NOT NULL constraint on these two columns.
        TemporaryWallet.Execute(connection, $"""
            PRAGMA writable_schema = ON;
            UPDATE sqlite_schema SET sql = replace(sql, 'AmountInvested TEXT CHECK', 'AmountInvested TEXT NOT NULL CHECK')
                WHERE name = 'TB_CRYPTO_COINS';
            UPDATE sqlite_schema SET sql = replace(sql, 'Invested TEXT CHECK', 'Invested TEXT NOT NULL CHECK')
                WHERE name = 'TB_PORTFOLIO_HISTORY_POSITIONS';
            PRAGMA writable_schema = OFF;
            PRAGMA user_version = {version};
            """);
    }

    private static (ImportService Service, MarketQuoteService Market) Services(HistoryFixture fixture)
    {
        var market = fixture.Network.Service(_ => throw new InvalidOperationException("Import requires no HTTP."), out _);
        return (new ImportService(new WalletImportSnapshotReader(fixture.Wallet.Database), market), market);
    }

    private static ImportAssetPlan Asset(ImportPlan plan, string symbol) => Assert.Single(plan.Assets, asset => asset.Asset == symbol);

    private static void AssertApplied(ImportCommitResult result)
    {
        Assert.True(result.Status == ImportCommitStatus.Applied, $"{result.Status}: {result.Rejection} {result.Cause}");
        Assert.NotNull(result.BackupPath);
    }

    private static ImportApproval Approve(ImportService service, ImportPlan plan, PositionReconstructionEvidence evidence)
    {
        var result = service.Confirm(plan, new(plan.Id, true, []), evidence, cancellationToken: Token);
        Assert.Equal(ImportApprovalStatus.Approved, result.Status);
        return result.Approval!;
    }

    private static Task<PreparedImport> Prepare(ImportService service, PositionReconstructionEvidence evidence, Position[] positions,
        DateTimeOffset? start = null) => ReadSource(service, evidence, positions, start ?? Start);

    private static async Task<PreparedImport> ReadSource(ImportService service, PositionReconstructionEvidence evidence, Position[] positions,
        DateTimeOffset start)
    {
        string csv = "User ID,Time,Account,Operation,Coin,Change,Remark\n" + string.Join('\n',
            positions.Select((item, index) => FormattableString.Invariant(
                $"synthetic,{Start.AddSeconds(index + 1):yyyy-MM-dd HH:mm:ss},Spot,Deposit,{item.Symbol},{item.Quantity},")));
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        return await service.PrepareAsync(stream, new(TimeZoneInfo.Utc, start, start.AddDays(1), BinanceCsvCoverage.Partial),
            evidence, cancellationToken: Token);
    }

    private static async Task<ImportPlan> Plan(ImportService service, PositionReconstructionEvidence evidence, Position[] positions,
        params (string Symbol, ImportAssetSelection Choice)[] choices) =>
        service.Preview(await Prepare(service, evidence, positions), Choices(choices), Token);

    private static Dictionary<string, ImportAssetSelection> Choices(params (string Symbol, ImportAssetSelection Choice)[] options) =>
        options.ToDictionary(option => option.Symbol, option => option.Choice);

    private static PositionReconstructionEvidence Evidence(params Position[] positions) =>
        new(positions.ToDictionary(item => new InventoryKey("Spot", item.Symbol), _ => new InventoryCoverage(Proof, ZeroFromInception: Proof)),
            positions.Select((item, index) => (Record: index + 2, Amount: new HistoricUsdAmount(item.Capital, Proof)))
                .ToDictionary(item => item.Record, item => new HistoricalOperationEvidence(item.Amount)));

    private sealed record Position(string Symbol, decimal Quantity, decimal Capital);
}
