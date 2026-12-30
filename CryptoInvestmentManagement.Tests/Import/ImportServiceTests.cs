using System.Collections.Immutable;
using System.Text;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Domain.History;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.Import;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Tests.MarketData;
using CryptoInvestmentManagement.Tests.Storage;
using Xunit;
using static CryptoInvestmentManagement.Tests.MarketData.MarketTestContext;

namespace CryptoInvestmentManagement.Tests.Import;

public sealed class ImportServiceTests
{
    [Theory]
    [InlineData("1.000001", "800", false)]
    [InlineData("1", "999", true)]
    [InlineData("0.999999", "800", true)]
    [InlineData("0.5", "10000", false)]
    public void ForecastsOnlySmallRepresentableResiduals(string unpriced, string basis, bool expected)
    {
        var remaining = decimal.Parse(unpriced, System.Globalization.CultureInfo.InvariantCulture);
        var capital = decimal.Parse(basis, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, CryptoInvestmentManagement.Domain.Import.InventoryArithmetic
            .EstimateResidualCapital(1000m, remaining, capital).HasValue);
    }

    [Fact]
    public void ResidualWithMoreDecimalPlacesThanTheWholeBalanceRemainsEstimable()
    {
        const decimal residue = 0.0000000123456789123456789123m;
        var estimate = CryptoInvestmentManagement.Domain.Import.InventoryArithmetic.EstimateResidualCapital(80m, residue, 500m);
        Assert.True(estimate > 500m && estimate < 500.000001m);
    }

    [Fact]
    public async Task EstimatedResidualSurvivesReopeningAndManualEditClearsProvenance()
    {
        using var local = new Fixture();
        var source = await PrepareExport(local.Service,
            Row("A", "999", 1, operation: "Transaction Buy"),
            Row("USD", "-999", 1, operation: "Transaction Spend"),
            Row("A", "1", 2, operation: "Deposit"));
        Assert.Equal(ImportCommitStatus.Applied, local.Service.ApplyAutomatically(source, Token).Status);
        var reader = new WalletImportSnapshotReader(new WalletDatabase(local.Wallet.DatabasePath));
        var saved = Assert.Single(reader.Read(Token).Positions);
        Assert.Equal(1000m, saved.CapitalUsd);
        Assert.True(saved.Acquisition!.Estimated);
        Assert.Equal(999m, saved.Acquisition.KnownRemainingUsd);
        Assert.Equal(ImportCommitStatus.NoChanges, local.Service.ApplyAutomatically(source, Token).Status);
        Assert.True(local.Wallet.Service.UpdateCoin(saved.Id, new Coin(saved.Id, "A", 1000m, 1010m, 0m)));
        Assert.Null(Assert.Single(reader.Read(Token).Positions).Acquisition);
    }

    private static readonly DateTimeOffset Start = new(2045, 1, 5, 0, 0, 0, TimeSpan.Zero);
    private static readonly BinanceCsvContext Interval = new(TimeZoneInfo.Utc, Start, Start.AddDays(1), BinanceCsvCoverage.Partial);
    private static readonly LocalImportEvidence Proof = new("synthetic-proof");
    private const string Header = "User ID,Time,Account,Operation,Coin,Change,Remark";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ExportReconstructsPurchasesSalesConversionAndFeesFromCsvAlone()
    {
        using var local = new Fixture();
        var prepared = await PrepareExport(local.Service,
            Row("BTC", "2.0000000000000000000000000000", 1, operation: "Transaction Buy"),
            Row("USD", "-20", 1, operation: "Transaction Spend"),
            Row("USD", "-2", 1, operation: "Transaction Fee"),
            Row("BTC", "2.5", 2, operation: "Transaction Buy"),
            Row("USD", "-38", 2, operation: "Transaction Spend"),
            Row("BTC", "-0.5", 2, operation: "Transaction Fee"),
            Row("BTC", "-1", 3, operation: "Transaction Sold"),
            Row("USD", "18", 3, operation: "Transaction Revenue"),
            Row("USD", "-1", 3, operation: "Transaction Fee"),
            Row("BTC", "-0.5", 4, operation: "Withdraw"),
            Row("USD", "-0.0000000000000000000000000025", 5, operation: "Binance Convert"),
            Row("ETH", "0.0000000000000000000000000001", 5, operation: "Binance Convert"));
        var plan = local.Service.Preview(prepared, cancellationToken: Token);
        Assert.Equal(2, plan.Assets.Length);
        Assert.Equal(new ImportPositionValues(2.5m, 37.5m, 15m), Asset(plan, "BTC").Reconstructed);
        Assert.Equal(new ImportPositionValues(0.0000000000000000000000000001m, 0.0000000000000000000000000025m, 25m),
            Asset(plan, "ETH").Reconstructed);
        Assert.All(plan.Assets, item => Assert.Equal(ImportAction.Add, item.Action));
        Assert.Equal(BinanceCsvCoverage.Unknown, prepared.Source.Coverage);
        Assert.Equal(Start.AddSeconds(1), prepared.Source.IntervalStart);
        Assert.Equal(Start.AddSeconds(5), prepared.Source.IntervalEnd);
        Assert.Empty(local.Handler.Requests);
    }

    [Fact]
    public async Task ExportCountsAnIdentifiableP2PSaleWithoutChangingTheRemainingAverage()
    {
        using var local = new Fixture();
        var prepared = await PrepareExport(local.Service,
            Row("TOKEN", "3", 1, operation: "Transaction Buy"), Row("USD", "-30", 1, operation: "Transaction Spend"),
            Row("TOKEN", "-1", 2, operation: "P2P Trading"), Row("BRL", "50", 2, operation: "P2P Trading"));
        var asset = Assert.Single(prepared.Reconstruction.Assets, row => row.Asset == "TOKEN");
        Assert.Equal(2m, asset.Quantity);
        Assert.Equal(1m, asset.SoldQuantity);
        Assert.Equal(30m, asset.HistoricalOutlayUsd);
        Assert.Equal(20m, asset.CapitalUsd);
        Assert.Equal(10m, asset.AverageUsd);
        Assert.DoesNotContain(prepared.Reconstruction.Assets, row => row.Asset == "BRL");
    }

    [Fact]
    public async Task NewerExportReplacesEarlierBalanceAfterSaleFeesAndFiatWithdrawal()
    {
        using var local = new Fixture();
        string[] earlier = [
            Row("BTC", "3", 1, operation: "Transaction Buy"), Row("USD", "-30", 1, operation: "Transaction Spend"),
            Row("USDT", "0.4", 2),
            Row("BTC", "0.2", 2, account: "Funding")
        ];
        var prior = await PrepareExport(local.Service, earlier);
        Assert.Equal(ImportCommitStatus.Applied, local.Service.ApplyAutomatically(prior, Token).Status);
        var wallet = new WalletImportSnapshotReader(local.Wallet.Database);
        var before = Assert.Single(wallet.Read(Token).Positions, row => row.Symbol == "BTC");
        Assert.Equal(3m, before.Quantity);

        // Binance can list the newest records first and the fiat withdrawal can leave a small positive cash balance.
        var current = await PrepareExport(local.Service, [
            Row("BRL", "-119.87", 5, operation: "Fiat Withdraw"),
            Row("BRL", "120", 4, operation: "Transaction Revenue"),
            Row("USDT", "-20.2", 4, operation: "Transaction Sold"),
            Row("BRL", "-0.12", 4, operation: "Transaction Fee"),
            Row("USDT", "20", 3, operation: "Transaction Revenue"),
            Row("USDT", "-0.2", 3, operation: "Transaction Fee"),
            Row("BTC", "-1", 3, operation: "Transaction Sold"),
            .. earlier]);
        Assert.Equal(0m, Assert.Single(current.Reconstruction.Assets, row => row.Asset == "USDT").Quantity);
        Assert.DoesNotContain(current.Reconstruction.Assets, row => row.Asset == "BRL");
        var result = local.Service.ApplyAutomatically(current, Token);
        Assert.Equal(ImportCommitStatus.Applied, result.Status);
        Assert.True(File.Exists(result.BackupPath));
        var after = Assert.Single(wallet.Read(Token).Positions);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(2m, after.Quantity);
        Assert.Equal(20m, after.CapitalUsd);
        Assert.Equal(10m, after.CapitalUsd / after.Quantity);
        Assert.Equal(1m, after.Acquisition!.SoldQuantity);
        Assert.Equal(30m, after.Acquisition.OutlayUsd);
        Assert.Equal(ImportCommitStatus.NoChanges, local.Service.ApplyAutomatically(current, Token).Status);
        Assert.Equal(after, Assert.Single(wallet.Read(Token).Positions));

        var existingCash = local.Insert("BRL", 50m, 10m);
        Assert.Equal(ImportCommitStatus.NoChanges, local.Service.ApplyAutomatically(current, Token).Status);
        Assert.Equal(50m, Assert.Single(wallet.Read(Token).Positions, row => row.Id == existingCash.Id).Quantity);
    }

    [Fact]
    public async Task ExportSeparatesPartialUnknownBasisFromOutlayAndRecoversAfterLiquidation()
    {
        using var local = new Fixture();
        var prepared = await PrepareExport(local.Service,
            Row("PART", "2", 1, operation: "Transaction Buy"), Row("USD", "-20", 1, operation: "Transaction Spend"),
            Row("PART", "2", 2), Row("PART", "-1", 3, operation: "Transaction Sold"),
            Row("USD", "15", 3, operation: "Transaction Revenue"),
            Row("RESET", "1", 4), Row("RESET", "-1", 5, operation: "Transaction Sold"),
            Row("USD", "10", 5, operation: "Transaction Revenue"),
            Row("RESET", "3", 6, operation: "Transaction Buy"), Row("USD", "-30", 6, operation: "Transaction Spend"));
        var part = Assert.Single(prepared.Reconstruction.Assets, row => row.Asset == "PART");
        Assert.Equal(3m, part.Quantity);
        Assert.Equal(2m, part.AcquiredQuantity);
        Assert.Equal(1m, part.SoldQuantity);
        Assert.Equal(20m, part.HistoricalOutlayUsd);
        Assert.Null(part.CapitalUsd);
        Assert.Equal(15m, part.KnownRemainingUsd);
        Assert.Equal(1.5m, part.UnpricedQuantity);
        var reset = Assert.Single(prepared.Reconstruction.Assets, row => row.Asset == "RESET");
        Assert.Equal(30m, reset.CapitalUsd);
        Assert.Equal(10m, reset.AverageUsd);
    }

    [Fact]
    public async Task ExportPairsUniqueFiatSettlementAcrossSecondsAndDoesNotPairRepeatedNotes()
    {
        using var local = new Fixture();
        const string reference = "Synthetic payment 91000000000000000000000001";
        const string ambiguous = "Synthetic payment 91000000000000000000000002";
        var prepared = await PrepareExport(local.Service,
            Row("USD", "-20", 1, operation: "Buy Crypto With Fiat") + reference,
            Row("BTC", "2", 7, operation: "Buy Crypto With Fiat") + reference,
            Row("USD", "-100", 10, operation: "Buy Crypto With Fiat") + ambiguous,
            Row("ETH", "2", 15, operation: "Buy Crypto With Fiat") + ambiguous,
            Row("SOL", "2", 17, operation: "Buy Crypto With Fiat") + ambiguous);
        var plan = local.Service.Preview(prepared, cancellationToken: Token);
        Assert.Equal(new ImportPositionValues(2m, 20m, 10m), Asset(plan, "BTC").Reconstructed);
        Assert.Null(Asset(plan, "ETH").Reconstructed.CapitalUsd);
        Assert.Null(Asset(plan, "SOL").Reconstructed.CapitalUsd);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-part1-of1")]
    public async Task HistoricalEstimateUsesExportClockAndSurvivesBackupAndManualEditing(string partSuffix)
    {
        using var local = new Fixture();
        long hour = Start.AddHours(3).ToUnixTimeMilliseconds();
        var market = local.Network.Service(uri =>
        {
            Assert.Equal("/api/v3/klines", uri.AbsolutePath);
            long window = (hour / 1209600000L) * 1209600000L;
            Assert.Contains($"startTime={window}", uri.Query);
            Assert.Contains("symbol=USDTUSD", uri.Query);
            return Json($"[[{hour},\"1.01\",\"1.01\",\"1.01\",\"1.01\",\"1\",{hour + 3599999}]]");
        }, out var handler);
        var service = local.WithMarket(market);
        using var csv = new MemoryStream(Encoding.UTF8.GetBytes(string.Join('\n', Header,
            Row("BTC", "2", 1, operation: "Transaction Buy"),
            Row("USDT", "-20", 1, operation: "Transaction Spend"),
            Row("BTC", "1", 2, operation: "Transaction Buy"),
            Row("USDT", "-10", 2, operation: "Transaction Spend"),
            Row("BTC", "-1", 3, operation: "Transaction Sold"),
            Row("USD", "15", 3, operation: "Transaction Revenue"))));
        var prepared = await service.PrepareMarketExportAsync(csv,
            $"Binance-Transaction-History-204501050000(UTC--3){partSuffix}.csv", Token);
        var asset = Assert.Single(prepared.Reconstruction.Assets, a => a.Asset == "BTC");
        Assert.True(asset.HasEstimatedCost);
        Assert.Equal(3m, asset.AcquiredQuantity);
        Assert.Equal(30.3m, asset.HistoricalOutlayUsd);
        Assert.Equal(20.2m, asset.CapitalUsd);
        Assert.Equal(10.1m, asset.AverageUsd);
        Assert.Single(handler.Requests);
        Assert.Equal(ImportCommitStatus.Applied, service.ApplyAutomatically(prepared, Token).Status);
        var saved = Assert.Single(new WalletImportSnapshotReader(local.Wallet.Database).Read(Token).Positions);
        Assert.Equal(20.2m, saved.CapitalUsd);
        Assert.True(saved.Acquisition!.Estimated);
        Assert.Equal(3m, saved.Acquisition.AcquiredQuantity);
        Assert.Equal(30.3m, saved.Acquisition.OutlayUsd);
        Assert.Equal(1m, saved.Acquisition.SoldQuantity);
        Assert.Equal(ImportCommitStatus.NoChanges, service.ApplyAutomatically(prepared, Token).Status);
        var backup = local.Wallet.PathFor("acquisition-v8.db");
        local.Wallet.Database.CreateBackup(backup);
        using var restored = new TemporaryWallet();
        restored.Database.RestoreBackupToNewWallet(backup);
        Assert.Equal(saved, Assert.Single(new WalletImportSnapshotReader(restored.Database).Read(Token).Positions));
        Assert.True(local.Wallet.Service.UpdateCoin(saved.Id, new Coin(saved.Id, "BTC", 2, 21, 0)));
        Assert.Null(Assert.Single(new WalletImportSnapshotReader(local.Wallet.Database).Read(Token).Positions).Acquisition);
        Assert.Equal(ImportCommitStatus.Applied, service.ApplyAutomatically(prepared, Token).Status);
    }

    [Fact]
    public async Task ExportLimitsPendingInventoryToAffectedAssetsAndDoesNotUseUsdtAsUsd()
    {
        using var local = new Fixture();
        var old = local.Insert("SHORT", 10, 90);
        var prepared = await PrepareExport(local.Service,
            Row("SHORT", "-1", 1, operation: "Withdraw"),
            Row("DEPOSIT", "3", 2),
            Row("BTC", "1", 3, operation: "Transaction Buy"),
            Row("USDT", "-28", 3, operation: "Transaction Spend"),
            Row("BAD", "1.2.3", 4),
            Row("NEW", "2", 5, operation: "Transaction Buy"),
            Row("USD", "-22", 5, operation: "Transaction Spend"));
        var preview = local.Service.Preview(prepared, new Dictionary<string, ImportAssetSelection> { ["NEW"] = new() }, Token);
        var shortage = Asset(preview, "SHORT");
        Assert.Equal(ImportAction.Preserve, shortage.Action);
        Assert.Equal(old.Id, Assert.Single(shortage.BeforePositions).Position.Id);
        Assert.True(shortage.ReconstructionIssues.HasFlag(ReconstructionIssue.NegativeInventory));
        Assert.True(Asset(preview, "DEPOSIT").ReconstructionIssues.HasFlag(ReconstructionIssue.HistoricalCostUnknown));
        Assert.True(Asset(preview, "BTC").ReconstructionIssues.HasFlag(ReconstructionIssue.HistoricalCostUnknown));
        Assert.True(Asset(preview, "USDT").ReconstructionIssues.HasFlag(ReconstructionIssue.NegativeInventory));
        Assert.True(Asset(preview, "BAD").ReconstructionIssues.HasFlag(ReconstructionIssue.UnresolvedGroup));
        var approved = local.Service.Confirm(preview, new(preview.Id, true, []), Token).Approval!;
        var applied = local.Service.Apply(approved, Token);
        Assert.Equal(ImportCommitStatus.Applied, applied.Status);
        Assert.Equal("NEW", Assert.Single(applied.Assets).Symbol);
        Assert.True(File.Exists(applied.BackupPath));
        Assert.Empty(local.Handler.Requests);
    }

    [Fact]
    public async Task ExportPreservesEqualRowsAndDoesNotAttachFeesToCompetingTrades()
    {
        using var local = new Fixture();
        var prepared = await PrepareExport(local.Service,
            Row("BTC", "8", 1, operation: "Transaction Buy"), Row("USD", "-80", 1, operation: "Transaction Spend"),
            Row("BTC", "-1", 2, operation: "Withdraw"), Row("BTC", "-1", 2, operation: "Withdraw"),
            Row("ETH", "2", 3, operation: "Transaction Buy"), Row("USD", "-10", 3, operation: "Transaction Spend"),
            Row("OTHER", "3", 3, operation: "Binance Convert"), Row("USD", "-6", 3, operation: "Binance Convert"),
            Row("USD", "-0.1", 3, operation: "Transaction Fee"));
        var plan = local.Service.Preview(prepared, cancellationToken: Token);
        Assert.Equal(new ImportPositionValues(6, 60, 10), Asset(plan, "BTC").Reconstructed);
        Assert.True(Asset(plan, "ETH").ReconstructionIssues.HasFlag(ReconstructionIssue.UnresolvedGroup));
        Assert.True(Asset(plan, "OTHER").ReconstructionIssues.HasFlag(ReconstructionIssue.UnresolvedGroup));
    }

    [Fact]
    public async Task ProofOfConversionDebitDoesNotInventUsdValuationForTheCredit()
    {
        using var local = new Fixture();
        var prepared = await PrepareExport(local.Service,
            Row("BTC", "4", 1, operation: "Transaction Buy"), Row("USD", "-80", 1, operation: "Transaction Spend"),
            Row("BTC", "-1", 2, operation: "Binance Convert"), Row("ETH", "5", 2, operation: "Binance Convert"));
        var plan = local.Service.Preview(prepared, cancellationToken: Token);
        Assert.Equal(new ImportPositionValues(3, 60, 20), Asset(plan, "BTC").Reconstructed);
        Assert.Equal(ImportAction.Add, Asset(plan, "BTC").Action);
        Assert.Equal(new ImportPositionValues(5, null, null), Asset(plan, "ETH").Reconstructed);
        Assert.True(Asset(plan, "ETH").ReconstructionIssues.HasFlag(ReconstructionIssue.HistoricalCostUnknown));
    }

    [Fact]
    public async Task MixedTimestampBasesBlockOnlyAssetsThatDependOnTheirRelativeOrder()
    {
        using var local = new Fixture();
        var prepared = await PrepareExport(local.Service,
            Row("BTC", "4", 1, operation: "Transaction Buy"), Row("USD", "-80", 1, operation: "Transaction Spend"),
            "synthetic,2045-01-05T00:00:02Z,Spot,Withdraw,BTC,-1,",
            "synthetic,2045-01-05T00:00:03Z,Spot,Transaction Buy,ETH,5,",
            "synthetic,2045-01-05T00:00:03Z,Spot,Transaction Spend,USD,-10,");
        var plan = local.Service.Preview(prepared, cancellationToken: Token);
        Assert.True(Asset(plan, "BTC").ReconstructionIssues.HasFlag(ReconstructionIssue.UncertainOrder));
        Assert.Equal(ImportAction.Add, Asset(plan, "ETH").Action);
    }

    [Fact]
    public async Task ExportKeepsSignedQuantitiesWhenCompetingLegsAndOrderLeaveCostUnknown()
    {
        using var local = new Fixture();
        var prepared = await PrepareExport(local.Service,
            Row("GOOD", "2", 1, operation: "Transaction Buy"), Row("USD", "-25", 1, operation: "Transaction Spend"),
            Row("ORIGIN", "2", 2, operation: "Transaction Buy"), Row("USD", "-20", 2, operation: "Transaction Spend"),
            Row("ORIGIN", "-0.5", 3, operation: "Binance Convert"), Row("DEST", "4", 3, operation: "Binance Convert"),
            Row("DEST", "1", 3, operation: "Binance Convert"), Row("ORIGIN", "-0.1", 3, operation: "Transaction Fee"),
            Row("USD", "1", 4, operation: "Unclassified export event"));
        var plan = local.Service.Preview(prepared, cancellationToken: Token);
        Assert.Equal(new ImportPositionValues(1.4m, null, null), Asset(plan, "ORIGIN").Reconstructed);
        Assert.Equal(new ImportPositionValues(5m, null, null), Asset(plan, "DEST").Reconstructed);
        Assert.True(Asset(plan, "ORIGIN").ReconstructionIssues.HasFlag(ReconstructionIssue.UncertainOrder));
        Assert.Equal(new ImportPositionValues(2m, 25m, 12.5m), Asset(plan, "GOOD").Reconstructed);
        Assert.Equal(ImportAction.Add, Asset(plan, "GOOD").Action);
    }

    [Fact]
    public async Task ExportSpotMovementsAffectQuantityRegardlessOfCostOrExternalEarnBalances()
    {
        using var local = new Fixture();
        var prepared = await PrepareExport(local.Service,
            Row("ASSET", "2", 1, operation: "Transaction Buy"), Row("USD", "-20", 1, operation: "Transaction Spend"),
            Row("ASSET", "-1", 2, operation: "Simple Earn Flexible Subscription"),
            Row("ASSET", "0.4", 3, operation: "Simple Earn Flexible Redemption"),
            Row("ASSET", "1", 2, account: "Earn", operation: "Simple Earn Flexible Subscription"),
            Row("ASSET", "-0.4", 3, account: "Earn", operation: "Simple Earn Flexible Redemption"),
            Row("SHORT", "-2", 1, operation: "Withdraw"), Row("SHORT", "3", 4));
        var plan = local.Service.Preview(prepared, cancellationToken: Token);
        Assert.Equal(new ImportPositionValues(1.4m, 14m, 10m), Asset(plan, "ASSET").Reconstructed);
        Assert.Null(Asset(plan, "SHORT").Reconstructed.Quantity);
        Assert.True(Asset(plan, "SHORT").ReconstructionIssues.HasFlag(ReconstructionIssue.NegativeInventory));
    }

    [Fact]
    public async Task ExportSeparatesDustConversionsFromOrdinaryConversionsAtTheSameSecond()
    {
        using var local = new Fixture();
        var prepared = await PrepareExport(local.Service,
            Row("DUST", "1", 1, operation: "Transaction Buy"), Row("USD", "-10", 1, operation: "Transaction Spend"),
            Row("DUST", "-0.2", 2, operation: "Small Assets Exchange BNB"),
            Row("BNB", "0.1", 2, operation: "Small Assets Exchange BNB"),
            Row("KNOWN", "3", 2, operation: "Binance Convert"), Row("USD", "-12", 2, operation: "Binance Convert"),
            Row("RECOVERY", "3", 3, operation: "Asset Recovery"),
            Row("RECOVERY", "-0.1", 4, operation: "Transfer Between Spot and Funding"),
            Row("RECOVERY", "0.1", 4, account: "Funding", operation: "Transfer Between Spot and Funding"));
        var plan = local.Service.Preview(prepared, cancellationToken: Token);
        Assert.Equal(new ImportPositionValues(3m, 12m, 4m), Asset(plan, "KNOWN").Reconstructed);
        Assert.Equal(new ImportPositionValues(0.1m, null, null), Asset(plan, "BNB").Reconstructed);
        Assert.Equal(new ImportPositionValues(2.9m, null, null), Asset(plan, "RECOVERY").Reconstructed);
        Assert.False(Asset(plan, "RECOVERY").ReconstructionIssues.HasFlag(ReconstructionIssue.UnsupportedOperation));
    }

    [Fact]
    public async Task PreviewsBeforeAndAfterWithoutChangingWalletCacheGoalsOrHistory()
    {
        using var local = new Fixture();
        var same = local.Insert("SAME", 3, 15);
        var update = local.Insert("EDIT", 2, 8, 25);
        var absent = local.Insert("ABSENT", 1, 7);
        local.RecordHistory(same, update, absent);
        var goal = local.Goals.Create(new(GoalType.AssetQuantity, 8, AssetSymbol: "EDIT"));
        local.Network.Cache.Save([new("EDIT", "EDITUSD", 4, local.Network.Clock.GetUtcNow(), local.Network.Clock.GetUtcNow())]);
        var walletHash = TemporaryWallet.Fingerprint(local.Wallet.DatabasePath);
        var cacheHash = TemporaryWallet.Fingerprint(local.Network.Path);
        var lockHash = TemporaryWallet.Fingerprint(local.Wallet.DatabasePath + ".cim-lock");
        var evidence = Evidence([("SAME", 3, 15), ("EDIT", 4, 20), ("NEW", 2, 9)]);
        var prepared = await Prepare(local.Service, evidence, [
            Row("SAME", "3"), Row("EDIT", "4", 2), Row("NEW", "2", 3), Row("PENDING", "1", 4)]);

        var unreviewed = local.Service.Preview(prepared, cancellationToken: Token);
        Assert.True(Asset(unreviewed, "EDIT").Issues.HasFlag(ImportPlanIssue.ScopeMatchRequired));
        var preview = local.Service.Preview(prepared, new Dictionary<string, ImportAssetSelection>
        {
            ["EDIT"] = new(ConfirmScopeMatch: true)
        }, Token);
        var replacement = Asset(preview, "EDIT");
        Assert.Equal(ImportAction.Replace, replacement.Action);
        Assert.Equal(update.Id, replacement.SurvivingPositionId);
        Assert.Equal(new ImportPositionValues(2, 8, 4), replacement.Before);
        Assert.Equal(new ImportPositionValues(4, 20, 5), replacement.After);
        Assert.Equal(25, replacement.BeforePositions[0].Position.TargetProfitPrice);
        Assert.Equal(1, replacement.BeforePositions[0].Position.HistoricalEntries);
        Assert.Contains(replacement.GoalImpacts, impact => impact.Goal == goal);
        Assert.Contains(replacement.GoalImpacts, impact => impact.Goal.IsLegacy);
        Assert.Equal(ImportQuoteMode.AutomaticAllowed, replacement.QuoteMode);
        Assert.Equal(ImportPlanIssue.ValuesUnchanged, Asset(preview, "SAME").Issues);
        Assert.Equal(ImportPlanIssue.AbsentFromSource, Asset(preview, "ABSENT").Issues);
        Assert.Equal(ImportAction.Add, Asset(preview, "NEW").Action);
        Assert.False(Asset(preview, "NEW").Selected);
        Assert.Equal(ImportPlanIssue.ReconstructionPending, Asset(preview, "PENDING").Issues);
        var approval = local.Service.Confirm(preview, new(preview.Id, true, []), evidence, cancellationToken: Token);
        Assert.Equal(ImportApprovalStatus.Approved, approval.Status);
        Assert.Equal(walletHash, TemporaryWallet.Fingerprint(local.Wallet.DatabasePath));
        Assert.Equal(cacheHash, TemporaryWallet.Fingerprint(local.Network.Path));
        Assert.Equal(lockHash, TemporaryWallet.Fingerprint(local.Wallet.DatabasePath + ".cim-lock"));
        Assert.Empty(local.Handler.Requests);
        Assert.Equal(3, new CoinORM(local.Wallet.Database).GetAllCoins().Count);
    }

    [Fact]
    public async Task CatalogDistinguishesSupportedUnsupportedAndUnknownAndNeverRefreshesInPreview()
    {
        using var local = new Fixture();
        var market = local.Network.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(Market("OKUSD", "OK", "USD"), Market("ALTUSDT", "ALT", "USDT"), Market("USDUSDT", "USD", "USDT"),
                Market("ODDBTC", "ODD", "BTC"), Market("FUTUSD", "FUT", "USD", spot: false))
            : Json("{}"), out var handler);
        // Seed only the already existing provider catalog, with a simulated unavailable ticker response.
        var warm = await market.RefreshAsync(["OK"], Token);
        Assert.Equal(MarketUpdateState.Failed, warm.UpdateState);
        int requestCount = handler.Requests.Length;
        var service = local.WithMarket(market);
        var evidence = Evidence([("OK", 2, 8), ("ALT", 1, 3), ("ODD", 1, 3), ("FUT", 1, 9)]);
        var prepared = await Prepare(service, evidence, [Row("OK", "2"), Row("ALT", "1"), Row("ODD", "1"), Row("FUT", "1")]);
        var plan = service.Preview(prepared, new Dictionary<string, ImportAssetSelection> { ["ODD"] = new() }, Token);
        Assert.Equal(MarketSupport.Supported, Asset(plan, "OK").MarketSupport.Availability);
        Assert.Equal(MarketSupport.Supported, Asset(plan, "ALT").MarketSupport.Availability);
        Assert.Equal(MarketSupport.Unsupported, Asset(plan, "ODD").MarketSupport.Availability);
        Assert.Equal(MarketSupport.Unsupported, Asset(plan, "FUT").MarketSupport.Availability);
        var odd = Asset(plan, "ODD");
        Assert.Equal(ImportAction.Add, odd.Action);
        Assert.Equal(ImportQuoteMode.ManualOnly, odd.QuoteMode);
        Assert.False(odd.AllowsAutomaticQuotes);
        Assert.False(odd.AllowsApiDependentFeatures);
        Assert.Equal(ImportApprovalStatus.Approved, service.Confirm(plan, new(plan.Id, true, []), evidence, cancellationToken: Token).Status);
        local.Network.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(ImportApprovalStatus.QuotePolicyChanged,
            service.Confirm(plan, new(plan.Id, true, []), evidence, cancellationToken: Token).Status);
        var expired = Asset(service.Preview(prepared, cancellationToken: Token), "ODD");
        Assert.Equal(MarketSupport.Unknown, expired.MarketSupport.Availability);
        Assert.Equal(ImportAction.Add, expired.Action);
        Assert.Equal(ImportQuoteMode.AutomaticAllowed, expired.QuoteMode);
        Assert.Equal(requestCount, handler.Requests.Length);
        Assert.False(File.Exists(local.Network.Path));
    }

    [Fact]
    public async Task PartialCatalogCannotProveAnAssetUnsupportedAndStaleQuoteCannotEnableAutomaticMode()
    {
        using var local = new Fixture();
        local.Network.Cache.Save([new MarketPrice("ORPHAN", "ORPHANUSD", 5,
            local.Network.Clock.GetUtcNow().AddHours(-2), local.Network.Clock.GetUtcNow().AddHours(-2))]);
        var market = local.Network.Service(uri => uri.AbsolutePath == CatalogPath
            ? Catalog(Market("KNOWNUSD", "KNOWN", "USD"), """{"status":"TRADING","isSpotTradingAllowed":true}""")
            : Tickers(("KNOWNUSD", "19")), out var handler);
        await market.RefreshAsync(["KNOWN"], Token);
        int requests = handler.Requests.Length;
        var service = local.WithMarket(market);
        var prepared = await Prepare(service, Evidence([("ORPHAN", 1, 5)]), [Row("ORPHAN", "1")]);
        var asset = Asset(service.Preview(prepared, cancellationToken: Token), "ORPHAN");
        Assert.Equal(MarketSupport.Unknown, asset.MarketSupport.Availability);
        Assert.Equal(ImportQuoteMode.AutomaticAllowed, asset.QuoteMode);
        Assert.Equal(requests, handler.Requests.Length);
    }

    [Fact]
    public async Task ConsolidationNeedsSurvivorScopeAndEachLinkedGoalReview()
    {
        using var local = new Fixture();
        var first = local.Insert("DUP", 1, 4, 25);
        var second = local.Insert("dup", 2, 12);
        local.RecordHistory(first, second);
        var legacy = Assert.Single(local.Goals.GetAll());
        var ordinary = local.Goals.Create(new(GoalType.PositionProfit, 10, PositionId: second.Id));
        var portfolio = local.Goals.Create(new(GoalType.PortfolioValue, 50));
        var evidence = Evidence([("DUP", 5, 30)]);
        var prepared = await Prepare(local.Service, evidence, [Row("DUP", "5")]);
        var defaultItem = Asset(local.Service.Preview(prepared, cancellationToken: Token), "DUP");
        Assert.Equal(ImportPlanIssue.MultiplePositions, defaultItem.Issues);
        Assert.Equal(ImportAction.Preserve, defaultItem.Action);
        var choices = new Dictionary<string, ImportAssetSelection>
        {
            ["DUP"] = new(SurvivorId: first.Id, ConfirmScopeMatch: true)
        };
        Assert.Equal(ImportPlanIssue.GoalReviewRequired, Asset(local.Service.Preview(prepared, choices, Token), "DUP").Issues);

        var reviews = ImmutableDictionary<Guid, GoalReviewDecision>.Empty
            .Add(legacy.Id, GoalReviewDecision.KeepAssociation).Add(ordinary.Id, GoalReviewDecision.MoveToSurvivor);
        choices["DUP"] = choices["DUP"] with { GoalReviews = reviews };
        var plan = local.Service.Preview(prepared, choices, Token);
        var item = Asset(plan, "DUP");
        Assert.Equal(ImportAction.Consolidate, item.Action);
        Assert.Equal(first.Id, item.SurvivingPositionId);
        Assert.Equal([second.Id], item.RemovedPositionIds);
        Assert.Equal(3, item.Before.Quantity);
        Assert.Equal(16, item.Before.CapitalUsd);
        Assert.Equal(5, item.After.Quantity);
        Assert.Equal(6, item.After.AverageUsd);
        Assert.All(item.BeforePositions, position => Assert.Equal(1, position.Position.HistoricalEntries));
        Assert.Contains(item.GoalImpacts, impact => impact.Goal.Id == ordinary.Id &&
            impact.Kind == ImportGoalImpactKind.MoveToSurvivor && impact.ProposedPositionId == first.Id);
        Assert.Equal(portfolio, Assert.Single(plan.PortfolioGoals));
        Assert.Equal(ImportApprovalStatus.Approved,
            local.Service.Confirm(plan, new(plan.Id, true, []), evidence, cancellationToken: Token).Status);
        Assert.Equal(second.Id, local.Goals.Get(ordinary.Id)!.Definition.PositionId);

        choices["DUP"] = choices["DUP"] with { SurvivorId = second.Id,
            GoalReviews = reviews.SetItem(legacy.Id, GoalReviewDecision.MoveToSurvivor).SetItem(ordinary.Id, GoalReviewDecision.KeepAssociation) };
        Assert.True(Asset(local.Service.Preview(prepared, choices, Token), "DUP").Issues.HasFlag(ImportPlanIssue.IncompatibleGoalReview));
    }

    [Fact]
    public async Task ProvenZeroRequiresSeparateExactRemovalConsentAndRetainsGoalAndHistoryAssociation()
    {
        using var local = new Fixture();
        var retiring = local.Insert("EXIT", 4, 20, 50);
        local.RecordHistory(retiring);
        var evidence = new PositionReconstructionEvidence(new Dictionary<InventoryKey, InventoryCoverage>
        {
            [new("Spot", "EXIT")] = new(Proof, new InventoryOpening(Start, 4, 20, Proof))
        });
        var prepared = await Prepare(local.Service, evidence, [Row("EXIT", "-4", operation: "Withdraw")]);
        var plan = local.Service.Preview(prepared, new Dictionary<string, ImportAssetSelection>
        {
            ["EXIT"] = new(ConfirmScopeMatch: true)
        }, Token);
        var item = Asset(plan, "EXIT");
        Assert.Equal(ImportAction.Remove, item.Action);
        Assert.True(item.RequiresSeparateRemovalConfirmation);
        Assert.Equal(new ImportPositionValues(0, 0, null), item.After);
        Assert.Equal(ImportGoalImpactKind.RetainFormerPositionId, Assert.Single(item.GoalImpacts).Kind);
        Assert.Equal(ImportApprovalStatus.RemovalConfirmationRequired,
            local.Service.Confirm(plan, new(plan.Id, true, []), evidence, cancellationToken: Token).Status);
        Assert.Equal(ImportApprovalStatus.RemovalConfirmationRequired,
            local.Service.Confirm(plan, new(plan.Id, true, [retiring.Id + 1]), evidence, cancellationToken: Token).Status);
        Assert.Equal(ImportApprovalStatus.Approved,
            local.Service.Confirm(plan, new(plan.Id, true, [retiring.Id]), evidence, cancellationToken: Token).Status);
        Assert.Single(new HistoryStore(local.Wallet.Database).GetPositionSeries(retiring.Id));
        Assert.NotNull(new CoinORM(local.Wallet.Database).GetById(retiring.Id));
    }

    [Fact]
    public async Task ConsentBindsSelectionWalletRevisionAndTheHistoricalEvidence()
    {
        using var local = new Fixture();
        var target = local.Insert("MATCH", 1, 5);
        var goal = local.Goals.Create(new(GoalType.PositionReturn, 22, PositionId: target.Id));
        var evidence = Evidence([("MATCH", 2, 12), ("EXTRA", 1, 9)]);
        var prepared = await Prepare(local.Service, evidence, [Row("MATCH", "2"), Row("EXTRA", "1")]);
        var choices = new Dictionary<string, ImportAssetSelection> { ["MATCH"] = new(ConfirmScopeMatch: true) };
        var plan = local.Service.Preview(prepared, choices, Token);
        var consent = new ImportConfirmation(plan.Id, true, []);
        choices["MATCH"] = new(Selected: false);
        choices["EXTRA"] = new();
        var newPlan = local.Service.Preview(prepared, choices, Token);
        Assert.True(Asset(plan, "MATCH").Selected);
        Assert.False(Asset(plan, "EXTRA").Selected);
        Assert.Equal(ImportApprovalStatus.ConfirmationRequired,
            local.Service.Confirm(newPlan, consent, evidence, cancellationToken: Token).Status);
        var approved = local.Service.Confirm(plan, consent, evidence, cancellationToken: Token).Approval!;
        var revised = Evidence([("MATCH", 2, 13), ("EXTRA", 1, 9)]);
        Assert.Equal(ImportApprovalStatus.EvidenceChanged, local.Service.ValidateApproval(approved, revised, cancellationToken: Token));
        var revisedPrepared = await Prepare(local.Service, revised, [Row("MATCH", "2"), Row("EXTRA", "1")]);
        Assert.NotEqual(prepared.EvidenceDigest, revisedPrepared.EvidenceDigest);
        Assert.Equal(13, Asset(local.Service.Preview(revisedPrepared, cancellationToken: Token), "MATCH").Reconstructed.CapitalUsd);
        local.Goals.Update(goal.Id, goal.Definition with { Desired = 24 });
        Assert.Equal(ImportApprovalStatus.WalletChanged,
            local.Service.ValidateApproval(approved, evidence, cancellationToken: Token));
        var current = local.Service.Preview(prepared, new Dictionary<string, ImportAssetSelection> { ["EXTRA"] = new() }, Token);
        new CoinORM(local.Wallet.Database).Update(target.Id, new Coin(target.Id, "MATCH", 1, 7, 0));
        Assert.Equal(ImportApprovalStatus.WalletChanged,
            local.Service.Confirm(current, new(current.Id, true, []), evidence, cancellationToken: Token).Status);
    }

    [Fact]
    public async Task AmbiguousAndFundingOnlySymbolsCannotChangeSpotPositions()
    {
        using var local = new Fixture();
        local.Insert("X", 4, 16);
        local.Insert("FUND", 2, 8);
        local.Insert("ABSENT", 1, 4);
        var evidence = Evidence([("X", 1, 7), ("x", 1, 9), ("FUND", 1, 6), ("ABSENT", 3, 27)]);
        var prepared = await Prepare(local.Service, evidence, [Row("X", "1"), Row("x", "1"), Row("FUND", "1", account: "Funding")]);
        var plan = local.Service.Preview(prepared, cancellationToken: Token);
        Assert.Equal(ImportPlanIssue.AmbiguousSymbol, Asset(plan, "X").Issues);
        Assert.Equal(ImportPlanIssue.ReconstructionPending, Asset(plan, "FUND").Issues);
        Assert.Equal(ImportPlanIssue.AbsentFromSource, Asset(plan, "ABSENT").Issues);
        Assert.All(plan.Assets, item => Assert.Equal(ImportAction.Preserve, item.Action));
    }

    [Fact]
    public async Task InvalidHeaderDoesNotCloseTheInput()
    {
        using var local = new Fixture();
        var evidence = Evidence([("NEW", 1, 5)]);
        byte[] bytes = Encoding.UTF8.GetBytes("\uFEFFWrong,Header\r\n" + new string('a', 20000));
        using var input = new NonSeekableMemory(bytes);
        var prepared = await local.Service.PrepareAsync(input, Interval, evidence, cancellationToken: Token);
        var plan = local.Service.Preview(prepared, cancellationToken: Token);
        Assert.Equal("Spot", plan.Source.AccountScope);
        Assert.Equal(Interval.IntervalStart, plan.Source.IntervalStart);
        Assert.True(input.CanRead);
        Assert.Equal(BinanceCsvIssue.InvalidHeader, Assert.Single(plan.BatchDiagnostics).Issue);
        Assert.Empty(plan.Assets);
        Assert.False(File.Exists(local.Network.Path));
    }

    [Fact]
    public void ReadOnlySnapshotDoesNotMigrateAndReadsOnlyCommittedWalletData()
    {
        using var local = new Fixture();
        var position = local.Insert("OLD", 1, 10);
        var goal = local.Goals.Create(new(GoalType.PositionReturn, 15, PositionId: position.Id));
        var reader = new WalletImportSnapshotReader(local.Wallet.Database);
        var old = reader.Read(Token);
        using (var connection = TemporaryWallet.Open(local.Wallet.DatabasePath))
        using (var transaction = connection.BeginTransaction(deferred: false))
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "UPDATE TB_CRYPTO_COINS SET Quantity = '2'; UPDATE TB_FINANCIAL_GOALS SET Desired = '20';";
            command.ExecuteNonQuery();
            var during = reader.Read(Token);
            Assert.Equal(old.Revision, during.Revision);
            transaction.Commit();
            var current = reader.Read(Token);
            Assert.NotEqual(old.Revision, current.Revision);
            Assert.Equal(2, Assert.Single(current.Positions).Quantity);
            Assert.Equal(20, Assert.Single(current.Goals).Definition.Desired);
            Assert.Equal(goal.Id, Assert.Single(current.Goals).Id);
        }
        using (var connection = TemporaryWallet.Open(local.Wallet.DatabasePath))
            TemporaryWallet.Execute(connection, "PRAGMA user_version = 3");
        var hash = TemporaryWallet.Fingerprint(local.Wallet.DatabasePath);
        Assert.Throws<InvalidDataException>(() => reader.Read(Token));
        Assert.Equal(hash, TemporaryWallet.Fingerprint(local.Wallet.DatabasePath));
        Assert.Empty(local.Handler.Requests);
    }

    private static ImportAssetPlan Asset(ImportPlan plan, string asset) => Assert.Single(plan.Assets, item => item.Asset == asset);

    private static string Row(string asset, string change, int second = 1, string account = "Spot", string operation = "Deposit") =>
        FormattableString.Invariant($"synthetic,2045-01-05 00:00:{second:00},{account},{operation},{asset},{change},");

    private static async Task<PreparedImport> Prepare(ImportService service, PositionReconstructionEvidence evidence, string[] rows)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Header + "\n" + string.Join('\n', rows)));
        return await service.PrepareAsync(stream, Interval, evidence, cancellationToken: Token);
    }

    private static async Task<PreparedImport> PrepareExport(ImportService service, params string[] rows)
    {
        using var stream = new NonSeekableMemory(Encoding.UTF8.GetBytes(Header + "\n" + string.Join('\n', rows)));
        return await service.PrepareAsync(stream, Token);
    }

    private static PositionReconstructionEvidence Evidence((string Symbol, decimal Quantity, decimal Capital)[] values) =>
        new(values.ToDictionary(row => new InventoryKey("Spot", row.Symbol), row => new InventoryCoverage(Proof, ZeroFromInception: Proof)),
            values.Select((row, index) => (Number: index + 2, Value: new HistoricalOperationEvidence(new HistoricUsdAmount(row.Capital, Proof))))
                .ToDictionary(row => row.Number, row => row.Value));

    private sealed class NonSeekableMemory(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }

    private sealed class Fixture : IDisposable
    {
        public TemporaryWallet Wallet { get; } = new();
        public MarketTestContext Network { get; } = new();
        public GoalStore Goals => new(Wallet.Database);
        public ImportService Service { get; }
        public ScriptedHandler Handler { get; }

        public Fixture()
        {
            Wallet.Database.InitializeNew();
            var market = Network.Service(_ => throw new InvalidOperationException("Preview must operate offline."), out var handler);
            Handler = handler;
            Service = WithMarket(market);
        }

        public ImportService WithMarket(MarketQuoteService market) => new(new WalletImportSnapshotReader(Wallet.Database), market);

        public Coin Insert(string symbol, decimal quantity, decimal capital, decimal target = 0)
        {
            var coin = new Coin(0, symbol, quantity, capital, target);
            new CoinORM(Wallet.Database).Insert(coin);
            return coin;
        }

        public void RecordHistory(params Coin[] coins)
        {
            var snapshot = new HistorySnapshot(new(DateOnly.FromDateTime(Start.DateTime), Start, 0, coins.Sum(coin => coin.AmountInvested),
                null, null, null, null, coins.Length, 0, HistoryCoverage.Unavailable, false),
                coins.Select(coin => new HistoricalPosition(coin.Id, coin.Symbol!, null, coin.Quantity, coin.AmountInvested,
                    coin.AveragePurchaseValue, null, null, null, null, HistoryQuoteState.Unavailable, null, false)).ToArray());
            Assert.Equal(HistoryWriteState.Recorded, new HistoryStore(Wallet.Database).Record(snapshot, 1, Token));
        }

        public void Dispose()
        {
            Network.Dispose();
            Wallet.Dispose();
        }
    }
}
