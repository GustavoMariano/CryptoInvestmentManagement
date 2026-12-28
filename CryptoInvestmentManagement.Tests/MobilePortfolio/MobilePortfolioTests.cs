using System.Net;
using System.Threading.Channels;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Domain.History;
using CryptoInvestmentManagement.Domain.Simulations;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Mobile.Resources.Localization;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using CryptoInvestmentManagement.Services.Goals;
using CryptoInvestmentManagement.Services.Import;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;
using CryptoInvestmentManagement.Infra.Storage;
using Microsoft.Data.Sqlite;
using Xunit;
using SimulationAmounts = CryptoInvestmentManagement.Domain.Simulations.PositionAmounts;

namespace CryptoInvestmentManagement.Tests.MobilePortfolio;

public sealed class MobilePortfolioTests
{
    [Fact]
    public void ImportedUnknownCapitalCanBePreservedOrCorrectedInTheMobileDraft()
    {
        var original = new Coin(7, "ASSET", 4m, null, 0m);
        var blank = PositionDraft.Read(PositionEntryMode.CalculateAverage, "ASSET", "4", "", "", "", original, null, true);
        Assert.Null(Assert.IsType<Coin>(blank.Coin).AmountInvested);
        var corrected = PositionDraft.Read(PositionEntryMode.CalculateAverage, "ASSET", "4", "12", "", "", original, null, true);
        var saved = Assert.IsType<Coin>(corrected.Coin);
        Assert.Equal(original.Id, saved.Id);
        Assert.Equal(12m, saved.AmountInvested);
        Assert.Equal(3m, saved.AveragePurchaseValue);
    }
    [Fact]
    public void ApplyingAReferenceQuoteInvalidatesPreviouslyCalculatedResults()
    {
        var culture = MobileText.Culture("en-US");
        var form = new SimulatorForm(SimulatorTool.BreakEven, culture, key => key, () => null);
        form.RefreshFields(culture, SimulationAlternative.Usd);
        form.Fields.Single(field => field.Key == "SimQuantity").Input = "2";
        form.Fields.Single(field => field.Key == "SimInvested").Input = "10";
        form.UseQuote(4m);
        form.Calculate();
        Assert.Equal(4m, Assert.IsType<BreakEvenOutcome>(form.Outcome).ReferencePriceUsd);
        form.UseQuote(8m);
        Assert.Null(form.Outcome);
        Assert.Empty(form.ResultValues());
        form.Calculate();
        Assert.Equal(8m, Assert.IsType<BreakEvenOutcome>(form.Outcome).ReferencePriceUsd);
    }

    [Fact]
    public async Task UnexpectedDocumentIsRejectedWithoutReadingItsPayload()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        fixture.Insert("BTC", 1m, 10m);
        var badDocument = new NonWalletStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Services.StageRestoreAsync("document.db",
            () => Task.FromResult<Stream>(badDocument), legacy: false, TestToken));
        Assert.Equal(16, badDocument.ReadBytes);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Services.Storage.Transfers));
        Assert.Single(fixture.Services.Coins.GetAllCoins());
    }

    private sealed class NonWalletStream : MemoryStream
    {
        public int ReadBytes { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Assert.InRange(ReadBytes + buffer.Length, 1, 16);
            buffer.Span.Clear();
            ReadBytes += buffer.Length;
            return ValueTask.FromResult(buffer.Length);
        }
    }

    [Fact]
    public async Task ManualRefreshJoinsTheSingleAutomaticRefreshDuringWalletChanges()
    {
        var transport = new BlockingTransport();
        await using var fixture = new WalletFixture(transport);
        fixture.Insert("BTC", 1m, 10m);
        fixture.Start();
        var initial = await fixture.ReadAsync();
        await fixture.Services.UpdatePreferencesAsync(settings => settings with { AutoRefreshEnabled = true });
        await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8), TestToken);

        Assert.True(await fixture.Services.RefreshAsync());
        Assert.Equal(1, transport.Calls);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.SavePositionAsync(new Coin(0, "ETH", 2m, 20m, 0m), initial));
        var latest = await fixture.ReadAsync();
        Assert.Equal(2, latest.Summary.Positions.Count);
        Assert.True(fixture.Services.Portfolio.IsCurrent(latest));
    }

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MobileImportRequiresForegroundAndPublishesAfterCommitWithoutHistory()
    {
        await using var fixture = new WalletFixture(new OfflineTransport(), history: true);
        var services = fixture.Services;
        using var csv = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            "User ID,Time,Account,Operation,Coin,Change,Remark\n" +
            "synthetic,2049-01-01 01:00:00,Spot,Transaction Buy,MOBILE,2,\n" +
            "synthetic,2049-01-01 01:00:00,Spot,Transaction Spend,USD,-12,"));
        var prepared = await services.Import.PrepareAsync(csv, TestToken);
        var plan = services.Import.Preview(prepared, new Dictionary<string, ImportAssetSelection> { ["MOBILE"] = new() }, TestToken);
        var confirmation = services.Import.Confirm(plan, new(plan.Id, true, []), TestToken);
        var approval = Assert.IsType<ImportApproval>(confirmation.Approval);
        var stopped = await services.ApplyImportAsync(approval, TestToken);
        Assert.Equal(ImportCommitStatus.Cancelled, stopped.Status);
        using var canceledWhileWaiting = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var canceled = services.WaitForImportForegroundAsync(canceledWhileWaiting.Token);
        var waiting = services.WaitForImportForegroundAsync(TestToken);
        Assert.False(waiting.IsCompleted);
        canceledWhileWaiting.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await canceled);
        fixture.Start();
        Assert.False((await waiting.WaitAsync(TimeSpan.FromSeconds(5), TestToken)).IsCancellationRequested);
        await fixture.ReadAsync();
        var history = services.History.GetSeries().ToArray();
        var committed = await services.ApplyImportAsync(approval, TestToken);
        Assert.Equal(ImportCommitStatus.Applied, committed.Status);
        var published = await fixture.ReadAsync();
        Assert.Null(published.HistoryRecording);
        Assert.Equal(2m, Assert.Single(published.Summary.Positions).Quantity);
        Assert.Equal(history, services.History.GetSeries());
        Assert.False(MobileServices.NeedsRefresh(published));
        Assert.Equal(ImportCommitStatus.Rejected,
            (await services.ApplyImportAsync(approval, TestToken)).Status);
    }

    [Theory]
    [InlineData("en-US", "$12,879.40", "83.33%", "$0.000000000125", "0.3333333333333333333333333333")]
    [InlineData("pt-BR", "US$ 12.879,40", "83,33%", "US$ 0,000000000125", "0,3333333333333333333333333333")]
    public void MobileNumbersUseDesktopGroupingAndPreserveExactValues(string language, string total, string percent,
        string smallQuote, string exactQuantity)
    {
        var culture = MobileText.Culture(language);
        Assert.Equal(total, PortfolioPresentation.Money(12879.404m, culture));
        Assert.Equal(percent, PortfolioPresentation.Percent(83.33333333333333333333333333m, culture));
        Assert.Equal(smallQuote, PortfolioPresentation.Unit(0.000000000125m, culture));
        Assert.Equal(exactQuantity, PortfolioPresentation.Quantity(1m / 3m, culture, exact: true));
        Assert.Equal("—", PortfolioPresentation.Unit(null, culture));
    }

    [Theory]
    [InlineData(nameof(SimulatorTool.Contribution), nameof(SimulationAlternative.Usd))]
    [InlineData(nameof(SimulatorTool.TargetAverage), nameof(SimulationAlternative.Usd))]
    [InlineData(nameof(SimulatorTool.FutureValue), nameof(SimulationAlternative.Usd))]
    [InlineData(nameof(SimulatorTool.ProfitTarget), nameof(SimulationAlternative.Usd))]
    [InlineData(nameof(SimulatorTool.ProfitTarget), nameof(SimulationAlternative.Percent))]
    [InlineData(nameof(SimulatorTool.PartialSale), nameof(SimulationAlternative.Quantity))]
    [InlineData(nameof(SimulatorTool.PartialSale), nameof(SimulationAlternative.Percent))]
    [InlineData(nameof(SimulatorTool.BreakEven), nameof(SimulationAlternative.Usd))]
    public void MobileSimulatorFormsReturnDomainResultsOffline(string toolName, string alternativeName)
    {
        var tool = Enum.Parse<SimulatorTool>(toolName);
        var alternative = Enum.Parse<SimulationAlternative>(alternativeName);
        var culture = MobileText.Culture("pt-BR");
        var form = new SimulatorForm(tool, culture, key => MobileText.Get(key, culture), () => null);
        form.RefreshFields(culture, alternative);
        var amounts = new SimulationAmounts(3m, 10m);
        foreach (var field in form.Fields)
            field.Input = field.Key switch
            {
                "SimQuantity" => "3", "SimInvested" => "10", "SimPurchasePrice" => "2", "SimDesiredAverage" => "2,5",
                "SimContribution" or "SimDesiredReturn" => "10", "SimDesiredProfit" => "5", "SimSoldQuantity" => "1",
                "SimSoldPercent" => "25", _ => "4"
            };

        form.Calculate();
        object? expected = (tool, alternative) switch
        {
            (SimulatorTool.Contribution, _) => ContributionSimulator.AfterPurchase(amounts, 2m, 10m).Value,
            (SimulatorTool.TargetAverage, _) => ContributionSimulator.ForTargetAverage(amounts, 2m, 2.5m).Value,
            (SimulatorTool.FutureValue, _) => PositionSimulator.FutureValue(amounts, 4m, 4m).Value,
            (SimulatorTool.ProfitTarget, SimulationAlternative.Percent) => PositionSimulator.QuoteForReturn(amounts, 10m).Value,
            (SimulatorTool.ProfitTarget, _) => PositionSimulator.QuoteForProfit(amounts, 5m).Value,
            (SimulatorTool.PartialSale, SimulationAlternative.Percent) => SaleSimulator.ByPercentage(amounts, 4m, 25m).Value,
            (SimulatorTool.PartialSale, _) => SaleSimulator.ByQuantity(amounts, 4m, 1m).Value,
            _ => PositionSimulator.BreakEven(amounts, 4m).Value
        };
        Assert.Equal(SimulationStatus.Valid, form.Status);
        Assert.Equal(expected, form.Outcome);
        Assert.NotEmpty(form.ResultValues());
    }

    [Fact]
    public async Task ProjectionHandlesResolvedAssetsAndMissingQuotesWithoutChangingWallet()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        fixture.Insert("BTC", 3m, 10m);
        fixture.Insert("BTC", 1m, 2m);
        fixture.Insert("UNQUOTED", 1m, 1m);
        fixture.Quote("BTC", 4m);
        var snapshot = fixture.Services.Portfolio.Load();
        var culture = MobileText.Culture("en-US");
        var form = new SimulatorForm(SimulatorTool.Projection, culture, key => MobileText.Get(key, culture), () => snapshot);
        form.RefreshFields(culture, SimulationAlternative.General);
        Assert.Single(form.Fields).Input = "50";
        form.Calculate();
        var general = Assert.IsType<PortfolioProjectionOutcome>(form.Outcome);
        var baseline = PortfolioSimulator.WithGeneralChange(snapshot.GetSimulationPositions(), 50m).Value!;
        Assert.Equal(baseline.Projected, general.Projected);
        Assert.Equal(baseline.Positions, general.Positions);
        Assert.Equal(ScenarioCoverage.Partial, general.Projected.Coverage);

        form.RefreshFields(culture, SimulationAlternative.PerAsset);
        Assert.Single(form.Fields, field => field.Asset is not null).Input = "6";
        Assert.Single(form.Fields, field => field.PositionId.HasValue).Input = "3";
        form.Calculate();
        var individual = Assert.IsType<PortfolioProjectionOutcome>(form.Outcome);
        Assert.Equal(ScenarioCoverage.Complete, individual.Projected.Coverage);
        Assert.Equal(27m, individual.Projected.ValueUsd);
        Assert.Equal(3, fixture.Services.Portfolio.Load().Summary.Positions.Count);
    }

    [Fact]
    public void SimulatorRelocalizationRetainsFullPrecisionAndDoesNotReinterpretInvalidText()
    {
        var english = MobileText.Culture("en-US");
        var portuguese = MobileText.Culture("pt-BR");
        var form = new SimulatorForm(SimulatorTool.BreakEven, english, key => key, () => null);
        form.RefreshFields(english, SimulationAlternative.Usd);
        form.Fields[0].Input = "0.1234567890123456789012345678";
        form.Fields[1].Input = "1,5.0";
        form.RefreshFields(portuguese, SimulationAlternative.Usd);
        Assert.Equal("0,1234567890123456789012345678", form.Fields[0].Input);
        Assert.Equal("1,5.0", form.Fields[1].Input);
        form.Calculate();
        Assert.Equal(SimulationStatus.InvalidInput, form.Status);
        form.Fields[1].Input = "3.5";
        form.Calculate();
        Assert.Equal(SimulationStatus.Valid, form.Status);
    }

    [Fact]
    public async Task GoalEditsUseAllTypesAndPreserveAbsentPositionAndPartialStates()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        fixture.Insert("BTC", 2m, 10m);
        fixture.Insert("UNQUOTED", 1m, 2m);
        fixture.Quote("BTC", 10m, seconds: -6000);
        fixture.Start();
        var snapshot = await fixture.ReadAsync();
        var id = snapshot.Summary.Positions.Single(row => row.Symbol == "BTC").Id;
        foreach (var type in Enum.GetValues<GoalType>())
        {
            var scope = new GoalDraft(type, 1m).Scope;
            var alternate = scope == GoalScope.Asset ? "1.1234567890123456789012345678" : "1,1234567890123456789012345678";
            var (draft, error) = GoalPresentation.ReadDraft(type, alternate,
                scope == GoalScope.Asset ? " btc " : null, scope == GoalScope.Position ? id : null, null);
            Assert.Null(error);
            Assert.Equal(1.1234567890123456789012345678m, draft!.Desired);
            Assert.Equal(PositionWriteResult.Saved, await fixture.Services.SaveGoalAsync(null, draft));
            snapshot = await fixture.ReadAsync();
        }
        var evaluations = FinancialGoalService.Evaluate(fixture.Services.Goals.GetAll(), snapshot);
        Assert.Equal(9, evaluations.Count);
        Assert.All(evaluations.Where(row => row.Goal.Definition.Scope == GoalScope.Portfolio), row =>
        {
            Assert.Equal(GoalState.InsufficientData, row.State);
            Assert.Equal("FinanceCoveragePartial", GoalPresentation.Quality(row, snapshot.Summary));
        });
        Assert.Contains(evaluations, row => row.Goal.Definition.Type == GoalType.AssetQuote && row.UsesStaleQuote);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.DeletePositionAsync(id, snapshot));
        var removed = await fixture.ReadAsync();
        var positionGoal = fixture.Services.Goals.GetAll().First(goal => goal.Definition.Scope == GoalScope.Position);
        var absent = Assert.Single(FinancialGoalService.Evaluate([positionGoal], removed));
        Assert.Equal(GoalState.MissingPosition, absent.State);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.SaveGoalAsync(positionGoal.Id, positionGoal.Definition with { Desired = 2m }));
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.DeleteGoalAsync(positionGoal.Id));
        Assert.Null(fixture.Services.Goals.Get(positionGoal.Id));
    }

    [Fact]
    public async Task HistoryOptInRecordsCurrentWalletAndQueriesPreserveGapsAndRemovedPositions()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        fixture.Insert("BTC", 2m, 10m);
        fixture.Quote("BTC", 10m);
        fixture.Start();
        var initial = await fixture.ReadAsync();
        Assert.Empty(fixture.Services.History.GetSeries());
        fixture.Services.Settings.Update(settings => settings with { PortfolioHistoryEnabled = true });
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.ReloadLocalAsync());
        var confirmed = await fixture.ReadAsync();
        var today = Assert.Single(fixture.Services.History.GetSeries());
        var details = fixture.Services.History.GetDetails(today.ReferenceDate)!;
        var past = today.ReferenceDate.AddDays(-2);
        var capture = details with { Summary = today with { ReferenceDate = past, EvaluatedAtUtc = today.EvaluatedAtUtc.AddDays(-2) } };
        Assert.Equal(HistoryWriteState.Recorded, new HistoryStore(fixture.Services.Wallet).Record(capture, 1, TestToken));
        fixture.Services.Settings.Update(settings => settings with { PortfolioHistoryEnabled = false });
        var id = Assert.Single(initial.Summary.Positions).Id;
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.DeletePositionAsync(id, confirmed));
        var deleted = await fixture.ReadAsync();
        Assert.Empty(deleted.Summary.Positions);
        var query = new HistoryQuery(HistoryScope.Position, id.ToString(), past, today.ReferenceDate);
        Assert.Null(query.Error);
        var points = query.Read(fixture.Services.History);
        Assert.Equal(2, points.Count);
        Assert.All(HistoryQuery.Runs(points, HistoryMetric.Value), run => Assert.Single(run));
        Assert.Equal(2, new HistoryQuery(HistoryScope.Asset, "BTC", null, null).Read(fixture.Services.History).Count);
        Assert.Equal(2, fixture.Services.History.GetSeries().Count);
        Assert.Equal(points[1], Assert.Single(Assert.Single(
            HistoryQuery.Runs([points[0] with { Value = null }, points[1]], HistoryMetric.Value))));
    }

    [Theory]
    [InlineData(0, "2,5", "25", "", "10")]
    [InlineData(1, "2.5", "", "10,00", "25")]
    [InlineData(2, "", "25,00", "10.00", "2.5")]
    public void EntryModesUseSharedAmounts(int mode, string quantity, string invested, string average, string calculated)
    {
        var culture = MobileText.Culture("en-US");
        var draft = PositionDraft.Read((PositionEntryMode)mode, " btc ", quantity, invested, average, "30",
            null, null, submitted: true);
        var coin = Assert.IsType<Coin>(draft.Coin);
        Assert.Equal("BTC", coin.Symbol);
        Assert.Equal(2.5m, coin.Quantity);
        Assert.Equal(25m, coin.AmountInvested);
        Assert.Equal(30m, coin.TargetProfitPrice);
        Assert.Equal(calculated, DecimalInput.Format(draft.Calculated!.Value, culture));
    }

    [Fact]
    public void PortugueseDraftPreservesExactPrecisionAndReportsInvalidFields()
    {
        var culture = MobileText.Culture("pt-BR");
        var draft = PositionDraft.Read(PositionEntryMode.CalculateAverage, "X".PadLeft(128, 'A'),
            "0.1234567890123456789012345678", "12,50", "", "", null, null, submitted: true);
        Assert.Equal(0.1234567890123456789012345678m, Assert.IsType<Coin>(draft.Coin).Quantity);

        var invalid = PositionDraft.Read(PositionEntryMode.CalculateAverage, "TWO WORDS", "0", "1,00000000000000000000000000001",
            "", "-1", null, null, submitted: true);
        Assert.Null(invalid.Coin);
        Assert.Equal("FieldSymbol", invalid.SymbolError);
        Assert.Equal("FieldPositive", invalid.QuantityError);
        Assert.Equal("FieldNumber", invalid.InvestedError);
        Assert.Equal("FieldNonnegative", invalid.TargetError);
        Assert.Equal("Informe um valor maior que zero.", MobileText.Get(invalid.QuantityError!, culture));
    }

    [Fact]
    public void SwitchingModeDoesNotRoundPersistedCapitalOrLegacyTarget()
    {
        var culture = MobileText.Culture("en-US");
        var original = new Coin(42, "btc", 3m, 1m, -5m);
        var first = PositionDraft.Read(PositionEntryMode.CalculateAverage, "btc", "3", "1", "", "-5",
            original, null, submitted: true);
        var draft = PositionDraft.Read(PositionEntryMode.CalculateInvested, "btc", "3", "",
            DecimalInput.Format(first.Calculated!.Value, culture), "-5", original, first.Amounts, submitted: true);
        var result = Assert.IsType<Coin>(draft.Coin);
        Assert.Equal(42, result.Id);
        Assert.Equal("btc", result.Symbol);
        Assert.Equal(1m, result.AmountInvested);
        Assert.Equal(-5m, result.TargetProfitPrice);
    }

    [Fact]
    public async Task WalletWritesPublishCommittedRowsAndKeepLinkedGoalHistory()
    {
        await using var fixture = new WalletFixture(new OfflineTransport(), history: true);
        fixture.Quote("BTC", 25m);
        fixture.Start();
        var empty = await fixture.ReadAsync();
        Assert.Equal(PortfolioCoverage.Empty, PortfolioPresentation.Coverage(empty.Summary));

        var original = new Coin(0, "BTC", 0.1234567890123456789012345678m, 2m, 0m);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.SavePositionAsync(original, empty));
        var first = await fixture.ReadAsync();
        var goal = fixture.Services.Goals.Create(new GoalDraft(GoalType.PositionValue, 50m, PositionId: original.Id));
        Assert.NotNull(fixture.Services.History.GetLatest());

        var duplicate = new Coin(0, "BTC", 2m, 30m, 0m);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.SavePositionAsync(duplicate, first));
        var second = await fixture.ReadAsync();
        Assert.Equal(2, second.Summary.Positions.Count);
        Assert.NotEqual(original.Id, duplicate.Id);
        Assert.Equal(PortfolioCoverage.Full, PortfolioPresentation.Coverage(second.Summary));
        Assert.Equal(original.Quantity, PortfolioPresentation.Find(second, original.Id)!.Quantity);
        Assert.Equal(duplicate.Quantity, PortfolioPresentation.Find(second, duplicate.Id)!.Quantity);

        var edit = new Coin(original.Id, "BTC", original.Quantity, 3m, 0m);
        Assert.Equal(PositionWriteResult.Conflict, await fixture.Services.SavePositionAsync(edit, first));
        var current = await fixture.ReadAsync();
        Assert.Equal(2m, PortfolioPresentation.Find(current, original.Id)!.AmountInvested);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.SavePositionAsync(edit, current));
        var edited = await fixture.ReadAsync();
        Assert.Equal(3m, PortfolioPresentation.Find(edited, original.Id)!.AmountInvested);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.DeletePositionAsync(original.Id, edited));
        var deleted = await fixture.ReadAsync();
        Assert.Null(PortfolioPresentation.Find(deleted, original.Id));
        Assert.Equal(duplicate.Id, Assert.Single(deleted.Summary.Positions).Id);
        Assert.Equal(goal.Id, fixture.Services.Goals.Get(goal.Id)!.Id);
        Assert.NotNull(fixture.Services.History.GetLatest());
    }

    [Fact]
    public async Task AllocationUsesValuedSubtotalAndKeepsColorWhenValueOrderChanges()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        var longSymbol = new string('L', 92);
        fixture.Insert("BTC", 1m, 5m);
        fixture.Insert("btc", 2m, 15m);
        fixture.Insert("ETH", 1m, 10m);
        fixture.Insert(longSymbol, 1m, 4m);
        fixture.Insert("UNQUOTED", 1m, 4m);
        fixture.Quote("BTC", 10m);
        fixture.Quote("ETH", 20m);
        fixture.Quote(longSymbol, 50m);
        var snapshot = fixture.Services.Portfolio.Load();
        Assert.Equal(PortfolioCoverage.Partial, PortfolioPresentation.Coverage(snapshot.Summary));
        Assert.Null(snapshot.Summary.CurrentValue);
        Assert.Equal(100m, snapshot.Summary.ValuedSubtotal);
        Assert.Null(snapshot.Summary.TotalProfit);
        var allocation = PortfolioPresentation.Allocation(snapshot);
        var btc = Assert.Single(allocation, row => row.Slice.Symbol == "BTC");
        Assert.Equal(30m, btc.Slice.Value);
        Assert.Equal(30m, btc.Slice.Percentage);
        Assert.Equal(longSymbol, allocation[0].Slice.Symbol);
        Assert.Equal(3, allocation.Select(row => row.Color).Distinct().Count());
        Assert.Equal(12, PortfolioPresentation.AllocationColors.Distinct().Count());
        fixture.Quote("BTC", 50m, seconds: 1);
        var later = PortfolioPresentation.Allocation(fixture.Services.Portfolio.Load());
        Assert.Equal("BTC", later[0].Slice.Symbol);
        Assert.Equal(btc.Color, later[0].Color);
    }

    [Fact]
    public async Task NumericSortingUsesExactDecimalsAndRetainsIndividualIdsAndMissingValues()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        fixture.Insert("BTC", 0.19m, 41m);
        fixture.Insert("ETH", 1.1m, 10m);
        fixture.Insert("BTC", 0.2m, 20m);
        var snapshot = fixture.Services.Portfolio.Load();
        var culture = MobileText.Culture("pt-BR");
        Assert.Equal(PortfolioCoverage.Unavailable, PortfolioPresentation.Coverage(snapshot.Summary));
        Assert.Empty(PortfolioPresentation.Allocation(snapshot));
        Assert.Equal("—", PortfolioPresentation.Money(snapshot.Summary.CurrentValue, culture));
        var sorted = PortfolioPresentation.Sort(snapshot.Summary.Positions, PositionSort.Quantity, false, culture).ToArray();
        Assert.Equal(new[] { 0.19m, 0.2m, 1.1m }, sorted.Select(position => position.Quantity));
        Assert.NotEqual(sorted[0].Id, sorted[1].Id);
        Assert.Equal(new[] { "BTC", "BTC", "ETH" },
            PortfolioPresentation.Sort(sorted, PositionSort.Symbol, false, culture).Select(position => position.Symbol));

        fixture.Quote("BTC", 100m);
        var partial = fixture.Services.Portfolio.Load();
        var byValue = PortfolioPresentation.Sort(partial.Summary.Positions, PositionSort.CurrentValue, true, culture).ToArray();
        Assert.Equal(new decimal?[] { 20m, 19m, null }, byValue.Select(position => position.CurrentValue));
        Assert.Equal("<0,01%", PortfolioPresentation.Percent(0.0001m, culture));
    }

    [Fact]
    public async Task OfflineRefreshRetainsTheCachedAmountsAndTimestamp()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        fixture.Insert("BTC", 2m, 10m);
        fixture.Quote("BTC", 25m, seconds: -6000);
        fixture.Start();
        var before = await fixture.ReadAsync();
        Assert.Equal(50m, before.Summary.CurrentValue);
        Assert.True(before.HasStalePrices);

        Assert.True(await fixture.Services.RefreshAsync());
        var offline = await fixture.ReadAsync();
        Assert.True(PortfolioPresentation.IsOffline(offline.Market));
        Assert.True(offline.HasStalePrices);
        Assert.Equal(before.Summary.CurrentValue, offline.Summary.CurrentValue);
        Assert.Equal(PortfolioPresentation.LatestQuote(before), PortfolioPresentation.LatestQuote(offline));
        Assert.Equal(QuoteAvailability.Stale, offline.Market.ForSymbol("BTC").Availability);
    }

    [Fact]
    public async Task ConcurrentRefreshAndWritesDoNotPublishAnObsoleteSnapshot()
    {
        var transport = new BlockingTransport();
        await using var fixture = new WalletFixture(transport);
        fixture.Insert("BTC", 1m, 10m);
        fixture.Start();
        var baseline = await fixture.ReadAsync();
        var pending = fixture.Services.RefreshAsync();
        await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8), TestToken);
        Assert.True(await fixture.Services.RefreshAsync());
        Assert.Equal(1, transport.Calls);

        var next = new Coin(0, "ETH", 2m, 20m, 0m);
        Assert.Equal(PositionWriteResult.Saved, await fixture.Services.SavePositionAsync(next, baseline));
        var changed = await fixture.ReadAsync();
        Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(8), TestToken));
        Assert.True(transport.Cancelled);
        Assert.Equal(2, changed.Summary.Positions.Count);
        Assert.False(fixture.HasQueuedSnapshot);
        Assert.True(fixture.Services.Portfolio.IsCurrent(changed));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(15)]
    [InlineData(30)]
    public async Task MobileRefreshPreferencesTakeEffectWithTheExistingForegroundSession(int minutes)
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        fixture.Insert("BTC", 1m, 10m);
        fixture.Start();
        var snapshot = await fixture.ReadAsync();
        var service = fixture.Services;
        var initial = service.Settings.Load().Settings;
        var next = await service.UpdatePreferencesAsync(settings => settings with { AutoRefreshEnabled = true, AutoRefreshMinutes = minutes });
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(minutes, service.Settings.Load().Settings.AutoRefreshMinutes);
        Assert.False(MobileServices.AutomaticRefreshDue(next, snapshot, now.AddMinutes(-minutes).AddSeconds(1), now));
        Assert.True(MobileServices.AutomaticRefreshDue(next, snapshot, now.AddMinutes(-minutes), now));
        Assert.False(MobileServices.AutomaticRefreshDue(initial, snapshot, null, now));
        var disabled = await service.UpdatePreferencesAsync(settings => settings with { AutoRefreshEnabled = false });
        Assert.False(MobileServices.AutomaticRefreshDue(disabled, snapshot, null, now));
        Assert.True(await service.RefreshAsync());
    }

    [Theory]
    [InlineData("Csv")]
    [InlineData("Xlsx")]
    public async Task ExportUsesTheConfirmedSnapshotAndRemovesCanceledStaging(string kind)
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        fixture.Insert("BTC", 0.1234567890123456789012345678m, 2000.123456789012345678901234m);
        var service = fixture.Services;
        var snapshot = service.Portfolio.Load();
        fixture.Insert("ETH", 2m, 10m);
        var format = Enum.Parse<ExportFormat>(kind);
        var artifact = await service.ExportAsync(snapshot, format);
        var reference = Path.Combine(Path.GetDirectoryName(service.Storage.Root)!, "reference." + kind.ToLowerInvariant());
        service.Exporter.Export(reference, snapshot);
        var contents = await File.ReadAllBytesAsync(artifact.Path, TestToken);
        if (format == ExportFormat.Csv)
        {
            Assert.Equal(new byte[] { 0xef, 0xbb, 0xbf }, contents[..3]);
            Assert.Equal(await File.ReadAllBytesAsync(reference, TestToken), contents);
        }
        else
        {
            using var expected = System.IO.Compression.ZipFile.OpenRead(reference);
            using var actual = System.IO.Compression.ZipFile.OpenRead(artifact.Path);
            Assert.Equal(expected.Entries.Select(entry => entry.FullName), actual.Entries.Select(entry => entry.FullName));
            foreach (var entry in actual.Entries.Where(entry => entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal)))
            {
                using var left = new StreamReader(expected.GetEntry(entry.FullName)!.Open());
                using var right = new StreamReader(entry.Open());
                Assert.Equal(await left.ReadToEndAsync(TestToken), await right.ReadToEndAsync(TestToken));
            }
        }

        Assert.Equal(DocumentDelivery.Canceled, await service.DataFiles.SendAsync(artifact,
            (_, _) => Task.FromResult(DocumentDelivery.Canceled), TestToken));
        artifact.Dispose();
        Assert.False(Directory.Exists(artifact.Directory));
    }

    [Fact]
    public async Task SharedArtifactSurvivesDeliveryUntilItsRetentionPeriodExpires()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        var service = fixture.Services;
        using var artifact = await service.CreateBackupAsync();
        var clock = DateTimeOffset.UtcNow;
        var result = await service.DataFiles.SendAsync(artifact, (path, _) =>
        {
            service.DataFiles.Prune(clock.AddDays(2));
            Assert.True(File.Exists(path));
            return Task.FromResult(DocumentDelivery.Shared);
        }, TestToken);
        Assert.Equal(DocumentDelivery.Shared, result);
        artifact.Dispose();
        service.DataFiles.Prune(clock);
        Assert.True(File.Exists(artifact.Path));
        service.DataFiles.Prune(clock.AddDays(2));
        Assert.False(Directory.Exists(artifact.Directory));
    }

    [Fact]
    public async Task BackupAndRestoreKeepUncheckpointedRowsAndDevicePreferences()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        var service = fixture.Services;
        var before = Path.Combine(Path.GetDirectoryName(service.Storage.Root)!, "desktop.db");
        await using var keepWal = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = service.Storage.Wallet,
            Pooling = false
        }.ConnectionString);
        await keepWal.OpenAsync(TestToken);
        await using (var command = keepWal.CreateCommand())
        {
            command.CommandText = "PRAGMA journal_mode=WAL;";
            Assert.Equal("wal", await command.ExecuteScalarAsync(TestToken));
            command.CommandText = """
                PRAGMA wal_autocheckpoint=0;
                INSERT INTO TB_CRYPTO_COINS (Symbol, Quantity, AmountInvested, TargetProfitPrice)
                VALUES ('BTC', '0.1234567890123456789012345678', '10', '0'), ('BTC', '1', '5', '0');
                """;
            await command.ExecuteNonQueryAsync(TestToken);
        }
        service.Goals.Create(new GoalDraft(GoalType.AssetQuantity, 3m, "BTC"));
        Assert.True(new FileInfo(service.Storage.Wallet + "-wal").Length > 32);
        using (var outgoing = await service.CreateBackupAsync())
        {
            File.Copy(outgoing.Path, before);
            Assert.Equal(new WalletBackupInfo(7, 2, 1, 0), service.Wallet.InspectBackup(before));
        }
        await keepWal.CloseAsync();
        fixture.Insert("ETH", 1m, 60m);
        fixture.Start();
        var previous = await fixture.ReadAsync();
        Assert.Equal(3, previous.Summary.Positions.Count);
        var settings = await service.UpdatePreferencesAsync(current => current with { Language = "pt-BR", AutoRefreshMinutes = 15 });

        using var approved = await service.StageRestoreAsync("../desktop.db", () => Task.FromResult<Stream>(File.OpenRead(before)),
            legacy: false, TestToken);
        Assert.Equal("desktop.db", approved.Name);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RestoreAsync(approved, authorized: false));
        Assert.Equal(3, service.Coins.GetAllCoins().Count);
        Assert.True(await service.RestoreAsync(approved, authorized: true));
        var restored = await fixture.ReadAsync();
        Assert.Equal(2, restored.Summary.Positions.Count);
        Assert.All(restored.Summary.Positions, position => Assert.Equal("BTC", position.Symbol));
        Assert.Equal(0.1234567890123456789012345678m, restored.Summary.Positions[0].Quantity);
        Assert.Equal(settings, service.Settings.Load().Settings);
        var recoveryPath = Assert.Single(Directory.GetFiles(service.Storage.RecoveryBackups));
        Assert.Equal(3, service.Wallet.InspectBackup(recoveryPath).PositionCount);
        using var recovery = await service.StageRestoreAsync(Path.GetFileName(recoveryPath),
            () => Task.FromResult<Stream>(File.OpenRead(recoveryPath)), legacy: false, TestToken);
        Assert.True(await service.RestoreAsync(recovery, authorized: true));
        Assert.Equal(previous.Summary.Positions, (await fixture.ReadAsync()).Summary.Positions);
    }

    [Fact]
    public async Task InvalidInputAndFailedSafetyBackupLeaveTheWalletIntact()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        var service = fixture.Services;
        fixture.Insert("BTC", 2m, 5m);
        using var backup = await service.CreateBackupAsync();
        fixture.Insert("ETH", 1m, 1m);
        var valid = await service.StageRestoreAsync("wallet.db", () => Task.FromResult<Stream>(File.OpenRead(backup.Path)),
            legacy: false, TestToken);
        using (valid)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => service.StageRestoreAsync("invalid.db",
                () => Task.FromResult<Stream>(new MemoryStream([1, 2, 3, 4])), legacy: false, TestToken));
            Assert.Equal(2, Directory.GetDirectories(service.Storage.Transfers).Length);
            await File.WriteAllTextAsync(service.Storage.RecoveryBackups, "simulated blocked recovery location", TestToken);
            await Assert.ThrowsAnyAsync<IOException>(() => service.RestoreAsync(valid, authorized: true));
            Assert.Equal(2, service.Coins.GetAllCoins().Count);
        }
    }

    [Fact]
    public async Task ClearHistoryDrainsRefreshAndPreservesPortfolioGoalsAndSettings()
    {
        var transport = new BlockingTransport();
        await using var fixture = new WalletFixture(transport, history: true);
        var service = fixture.Services;
        fixture.Insert("BTC", 2m, 10m);
        fixture.Quote("BTC", 20m);
        var goal = service.Goals.Create(new GoalDraft(GoalType.PortfolioProfit, 15m));
        fixture.Start();
        var start = await fixture.ReadAsync();
        Assert.Single(service.History.GetSeries());
        var refresh = service.RefreshAsync();
        await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8), TestToken);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ClearHistoryAsync(authorized: false));
        Assert.Equal(1, await service.ClearHistoryAsync(authorized: true));
        await refresh.WaitAsync(TimeSpan.FromSeconds(8), TestToken);
        Assert.True(transport.Cancelled);
        Assert.Same(start, await fixture.ReadAsync());
        Assert.Empty(service.History.GetSeries());
        Assert.Equal(goal, Assert.Single(service.Goals.GetAll()));
        Assert.True(service.Settings.Load().Settings.PortfolioHistoryEnabled);
    }

    [Fact]
    public async Task ResetRemovesOnlyPrivateDataAndPublishesEmptyDefaults()
    {
        await using var fixture = new WalletFixture(new OfflineTransport(), history: true);
        var service = fixture.Services;
        fixture.Insert("BTC", 1m, 50m);
        fixture.Quote("BTC", 55m);
        service.Goals.Create(new GoalDraft(GoalType.PortfolioProfit, 15m));
        fixture.Start();
        await fixture.ReadAsync();
        var external = Path.Combine(Path.GetDirectoryName(service.Storage.Root)!, "external.db");
        using (var artifact = await service.CreateBackupAsync())
        {
            File.Copy(artifact.Path, external);
        }
        await File.WriteAllTextAsync(Path.Combine(service.Storage.Root, "unclassified-auxiliary"), "synthetic", TestToken);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ResetLocalDataAsync(authorized: false));
        Assert.True(Assert.IsType<LocalDataReset>(await service.ResetLocalDataAsync(authorized: true)).Complete);
        Assert.Empty((await fixture.ReadAsync()).Summary.Positions);
        Assert.Empty(service.Goals.GetAll());
        Assert.Empty(service.History.GetSeries());
        Assert.Equal(new LocalSettings(), service.Settings.Load().Settings);
        Assert.False(File.Exists(service.Storage.Quotes));
        Assert.False(File.Exists(Path.Combine(service.Storage.Root, "unclassified-auxiliary")));
        Assert.True(File.Exists(external));
        Assert.Equal(1, service.Wallet.InspectBackup(external).PositionCount);
    }

    [Fact]
    public async Task NextStartupFinishesAnInterruptedErasureWithoutReactivatingItsWallet()
    {
        await using var fixture = new WalletFixture(new OfflineTransport(), history: true);
        var service = fixture.Services;
        fixture.Insert("BTC", 8m, 100m);
        Assert.True(service.Storage.BeginErasure());
        Assert.False(File.Exists(service.Storage.Wallet));
        Assert.True(Directory.Exists(service.Storage.PendingErasure));
        fixture.Start();
        Assert.Empty((await fixture.ReadAsync()).Summary.Positions);
        Assert.False(Directory.Exists(service.Storage.PendingErasure));
        Assert.Equal(new LocalSettings(), service.Settings.Load().Settings);
    }

    [Fact]
    public async Task ErasureFailureDoesNotReportSuccessOrRemoveTheActiveWallet()
    {
        await using var fixture = new WalletFixture(new OfflineTransport());
        var service = fixture.Services;
        fixture.Insert("BTC", 1m, 10m);
        fixture.Start();
        await fixture.ReadAsync();
        await File.WriteAllTextAsync(service.Storage.PendingErasure, "simulated inaccessible erasure path", TestToken);
        Assert.Equal(new LocalDataReset(false, false), await service.ResetLocalDataAsync(authorized: true));
        Assert.Single(service.Coins.GetAllCoins());
        File.Move(service.Storage.PendingErasure, Path.Combine(Path.GetDirectoryName(service.Storage.Root)!, "test-obstruction"));
        Assert.Equal(new LocalDataReset(true, true), await service.ResetLocalDataAsync(authorized: true));
        Assert.Empty((await fixture.ReadAsync()).Summary.Positions);
    }

    [Theory]
    [InlineData("en-US", "Replace wallet", "Delete permanently")]
    [InlineData("pt-BR", "Substituir carteira", "Excluir definitivamente")]
    public void DestructiveActionsAreLocalizedIndependently(string locale, string replace, string erase)
    {
        var culture = MobileText.Culture(locale);
        Assert.Equal(replace, MobileText.Get("DataReplace", culture));
        Assert.Equal(erase, MobileText.Get("DataErase", culture));
        Assert.NotEqual(MobileText.Get("DataErase", culture), MobileText.Get("HistoryClear", culture));
    }

    private sealed class WalletFixture : IAsyncDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("CIM-MobilePortfolio-");
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        private readonly Channel<PortfolioSnapshot> _snapshots = Channel.CreateUnbounded<PortfolioSnapshot>();
        private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
        private Task? _foreground;
        public MobileServices Services { get; }
        public bool HasQueuedSnapshot => _snapshots.Reader.TryPeek(out _);

        public WalletFixture(HttpMessageHandler transport, bool history = false)
        {
            SQLitePCL.Batteries_V2.Init();
            Services = new MobileServices(new MobileStorage(_directory.FullName), transport);
            Services.Wallet.InitializeNew();
            Services.Settings.Save(new LocalSettings(AutoRefreshEnabled: false, PortfolioHistoryEnabled: history));
        }

        public void Insert(string symbol, decimal quantity, decimal invested) =>
            Services.Coins.InsertCoin(new Coin(0, symbol, quantity, invested, 0m));

        public void Quote(string symbol, decimal price, int seconds = 0)
        {
            var time = _now.AddSeconds(seconds);
            Services.Quotes.Save([new MarketPrice(symbol, symbol + "USD", price, time, time)]);
        }

        public void Start() => _foreground = Services.RunForegroundAsync(_ => { }, snapshot =>
        {
            if (snapshot is { } valid)
                _snapshots.Writer.TryWrite(valid);
        }, _stop.Token);

        public Task<PortfolioSnapshot> ReadAsync() =>
            _snapshots.Reader.ReadAsync(TestToken).AsTask().WaitAsync(TimeSpan.FromSeconds(8), TestToken);

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            if (_foreground is not null)
                await _foreground;
            _stop.Dispose();
            Services.Dispose();
            _directory.Delete(recursive: true);
        }
    }

    private sealed class OfflineTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.NameResolutionError, "Synthetic DNS failure"));
    }

    private sealed class BlockingTransport : HttpMessageHandler
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public bool Cancelled { get; private set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref _calls);
            Entered.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
