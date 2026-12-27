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
        Assert.Equal(2, result.Batch!.Assets.Length);
        Assert.NotNull(result.Portfolio);
        Assert.Null(result.Portfolio!.HistoryRecording);
        Assert.Single(fixture.Store.GetSnapshots());
        Assert.False(fixture.Portfolio(market).IsCurrent(historyBefore));
        var consolidation = Assert.Single(result.Batch.Assets, asset => asset.Symbol == "DUP");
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
        Assert.Equal(0, fixture.Wallet.Database.InspectBackup(result.BackupPath!).ImportBatchCount);
        Assert.Equal(3, fixture.Wallet.Database.InspectBackup(result.BackupPath!).PositionCount);
        fixture.Portfolio(market).Load();
        Assert.Equal(2, fixture.Store.GetSnapshots().Count);

        var reread = new ImportService(new WalletImportSnapshotReader(fixture.Wallet.Database), market);
        var replay = reread.Apply(approval, evidence, cancellationToken: Token);
        Assert.Equal(ImportCommitStatus.AlreadyApplied, replay.Status);
        Assert.Equal(result.Batch.Id, replay.Batch!.Id);
        Assert.Single(Directory.GetFiles(fixture.Wallet.Database.AutomaticBackupDirectory));
        Assert.Single(reread.ReadBatches(Token));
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
        Assert.Empty(service.ReadBatches(Token));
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
        Assert.Equal(CommittedImportAction.Remove, Assert.Single(result.Batch!.Assets).Action);
        Assert.Equal([position.Id], Assert.Single(result.Batch.Assets).AffectedIds);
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
        Assert.Empty(service.ReadBatches(Token));
        AssertApplied(service.Apply(approval, evidence, cancellationToken: Token));
        Assert.Equal(2, Directory.GetFiles(fixture.Wallet.Database.AutomaticBackupDirectory).Length);
    }

    [Fact]
    public async Task ConcurrentAppliesCanCommitOnlyOnceAndTheOtherCanRecoverByReplay()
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
        Assert.Single(service.ReadBatches(Token));
        Assert.Single(fixture.Wallet.Service.GetAllCoins());
        Assert.Equal(ImportCommitStatus.AlreadyApplied, service.Apply(approval, evidence, cancellationToken: Token).Status);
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
        Assert.Empty(service.ReadBatches(Token));
    }

    [Fact]
    public async Task SameFileCanApplyDisjointAssetsAndCorrectionsRequireNewDigestAndCurrentAncestor()
    {
        using var fixture = new HistoryFixture();
        var (service, _) = Services(fixture);
        Position[] rows = [new("A", 1, 3), new("B", 1, 7)];
        var evidence = Evidence(rows);
        var source = await Prepare(service, evidence, rows);
        var initial = service.Preview(source, Choices(("A", new())), Token);
        var first = service.Apply(Approve(service, initial, evidence), evidence, cancellationToken: Token);
        AssertApplied(first);
        var next = service.Preview(source, Choices(("B", new())), Token);
        Assert.True(Asset(next, "A").Issues.HasFlag(ImportPlanIssue.AlreadyImported));
        AssertApplied(service.Apply(Approve(service, next, evidence), evidence, cancellationToken: Token));
        Position[] correction = [new("A", 2, 9)];
        var newEvidence = Evidence(correction);
        var incoming = await Prepare(service, newEvidence, correction);
        var ordinary = service.Preview(incoming, Choices(("A", new(ConfirmScopeMatch: true))), Token);
        Assert.True(Asset(ordinary, "A").Issues.HasFlag(ImportPlanIssue.OverlappingImport));
        var amended = service.Preview(incoming, Choices(("A", new(ConfirmScopeMatch: true))), Token, correctsBatch: first.Batch!.Id);
        var applied = service.Apply(Approve(service, amended, newEvidence), newEvidence, cancellationToken: Token);
        AssertApplied(applied);
        Assert.Equal(first.Batch.Id, applied.Batch!.CorrectsBatch);
        Position[] third = [new("A", 3, 12)];
        var thirdSource = await Prepare(service, Evidence(third), third);
        var stale = service.Preview(thirdSource, Choices(("A", new(ConfirmScopeMatch: true))), Token, correctsBatch: first.Batch.Id);
        Assert.True(Asset(stale, "A").Issues.HasFlag(ImportPlanIssue.InvalidCorrection));
        var repeat = service.Preview(incoming, Choices(("A", new(ConfirmScopeMatch: true))), Token, correctsBatch: applied.Batch.Id);
        Assert.True(Asset(repeat, "A").Issues.HasFlag(ImportPlanIssue.AlreadyImported));
        var overlap = await Prepare(service, Evidence(third), third, start: Start.AddHours(-1));
        var overlapping = service.Preview(overlap, Choices(("A", new(ConfirmScopeMatch: true))), Token, correctsBatch: applied.Batch.Id);
        Assert.True(Asset(overlapping, "A").Issues.HasFlag(ImportPlanIssue.OverlappingImport));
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
        Assert.Null(unavailable.Market.ForSymbol("MAN").PriceUsd);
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
    public async Task V5BackupRestoreRetainsLedgerManualSettingsAndPreImportBackupRestoresOldState()
    {
        using var fixture = new HistoryFixture();
        var (service, market) = Services(fixture);
        var evidence = Evidence(new Position("NEW", 1, 4));
        var approval = Approve(service, await Plan(service, evidence, [new("NEW", 1, 4)], ("NEW", new())), evidence);
        var committed = service.Apply(approval, evidence, cancellationToken: Token);
        AssertApplied(committed);
        var id = Assert.Single(committed.Batch!.Assets).SurvivingId!.Value;
        var manual = new ManualUsdQuote(5.5m, fixture.Clock.GetUtcNow(), "local synthetic quote");
        new AssetQuoteService(fixture.Wallet.Database, market).SetManual("NEW", manual, [id]);
        var backup = fixture.Wallet.PathFor("roundtrip.db");
        fixture.Wallet.Database.CreateBackup(backup);
        Assert.Equal(1, fixture.Wallet.Database.InspectBackup(backup).ImportBatchCount);
        Assert.Equal(1, fixture.Wallet.Database.InspectBackup(backup).ManualAssetCount);
        using var destination = new TemporaryWallet();
        destination.Database.InitializeNew();
        destination.Database.RestoreBackup(backup);
        var read = new WalletImportSnapshotReader(destination.Database).Read(Token);
        Assert.Equal(id, Assert.Single(read.Positions).Id);
        Assert.Equal(committed.Batch.Id, Assert.Single(read.Batches).Id);
        Assert.Equal(manual, Assert.Single(read.QuoteSettings).ManualQuote);
        destination.Database.RestoreBackup(committed.BackupPath!);
        var reverted = new WalletImportSnapshotReader(destination.Database).Read(Token);
        Assert.Empty(reverted.Positions);
        Assert.Empty(reverted.QuoteSettings);
        Assert.Empty(reverted.Batches);
        Assert.True(File.Exists(committed.BackupPath));
    }

    private static void MarkV4(TemporaryWallet wallet)
    {
        using var connection = TemporaryWallet.Open(wallet.DatabasePath);
        TemporaryWallet.Execute(connection, """
            DROP TABLE TB_HISTORY_MANUAL_QUOTES;
            DROP TABLE TB_IMPORT_POSITION_IDS;
            DROP TABLE TB_IMPORT_ACTIONS;
            DROP TABLE TB_IMPORT_BATCHES;
            DROP TABLE TB_ASSET_QUOTE_SETTINGS;
            PRAGMA user_version = 4;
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
