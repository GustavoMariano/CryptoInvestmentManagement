using System.Net.Http;
using System.Text;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Desktop.ViewModels;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.ImportPresentation;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.Import;
using Xunit;

namespace CryptoInvestmentManagement.Desktop.Tests;

public sealed class ImportWorkflowTests
{
    private const string Csv = "User ID,Time,Account,Operation,Coin,Change,Remark\n" +
        "synthetic,2046-01-03 10:00:00,Spot,Deposit,NEW,2,\n" +
        "synthetic,2046-01-03 10:01:00,Spot,Withdraw,EXIT,-1,";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SelectedChangesRequireRemovalConsentAndCommitOnlyOnce()
    {
        using var fixture = new Fixture();
        var workflow = fixture.Workflow();
        await workflow.AnalyzeCommand.ExecuteAsync(null);
        Assert.Equal(ImportStep.Review, workflow.Step);
        Assert.Equal(2, workflow.EvidenceRecords.Count);
        Assert.False(workflow.Committed);
        foreach (var row in workflow.Rows)
            row.Selected = row.MatchScope = true;
        await workflow.ContinueCommand.ExecuteAsync(null);
        Assert.Equal(ImportStep.Confirm, workflow.Step);
        Assert.Equal([fixture.Exit.Id], workflow.RemovalIds);
        Assert.False(workflow.ApplyCommand.CanExecute(null));
        workflow.Confirmed = true;
        Assert.False(workflow.ApplyCommand.CanExecute(null));
        await workflow.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(ImportStep.Confirm, workflow.Step);
        Assert.Equal(fixture.Texts["ImportExplicitConsent"], workflow.Notice);
        Assert.Empty(fixture.Services.Import.ReadBatches(Token));
        workflow.RemovalsConfirmed = true;
        Assert.True(workflow.ApplyCommand.CanExecute(null));
        await workflow.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(ImportStep.Result, workflow.Step);
        Assert.Equal(ImportCommitStatus.Applied, workflow.CommitResult?.Status);
        Assert.True(File.Exists(workflow.BackupPath));
        Assert.False(workflow.CanBack);
        Assert.Null(workflow.ReloadedSnapshot!.HistoryRecording);
        Assert.Equal("NEW", Assert.Single(fixture.Services.Coins.GetAllCoins()).Symbol);
        Assert.True(Assert.Single(workflow.ReloadedSnapshot.Summary.Positions).Quantity > 0);
        await workflow.ApplyCommand.ExecuteAsync(null);
        Assert.Single(fixture.Services.Import.ReadBatches(Token));
        Assert.Equal(0, fixture.Transport.Requests);
    }

    [Fact]
    public async Task ChangedWalletOrEvidenceRequiresNewReviewAndConsent()
    {
        using var fixture = new Fixture();
        var workflow = fixture.Workflow();
        await workflow.AnalyzeCommand.ExecuteAsync(null);
        SelectNew(workflow);
        var first = workflow.Plan!.Id;
        await workflow.ContinueCommand.ExecuteAsync(null);
        workflow.Confirmed = true;
        fixture.Services.Coins.InsertCoin(new Coin(0, "LOCAL", 1, 5, 0));
        await workflow.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(ImportApprovalStatus.WalletChanged, workflow.CommitResult?.Rejection);
        Assert.Empty(fixture.Services.Import.ReadBatches(Token));
        workflow.BackCommand.Execute(null);
        workflow.BackCommand.Execute(null);
        Assert.Equal(ImportStep.Source, workflow.Step);
        workflow.Fields.History[0].Amount = "19";
        await workflow.AnalyzeCommand.ExecuteAsync(null);
        Assert.NotEqual(first, workflow.Plan!.Id);
        Assert.Equal(19m, workflow.Rows.Single(row => row.Asset == "NEW").Plan.Reconstructed.CapitalUsd);
        Assert.All(workflow.Rows, row => Assert.False(row.Selected));
        Assert.False(workflow.Confirmed);
    }

    [Fact]
    public async Task FailedBackupIsReportedBeforeCommitAndRemainsRetryableOnlyAfterReview()
    {
        using var fixture = new Fixture();
        var workflow = fixture.Workflow();
        await workflow.AnalyzeCommand.ExecuteAsync(null);
        SelectNew(workflow);
        await workflow.ContinueCommand.ExecuteAsync(null);
        File.WriteAllText(fixture.Services.Wallet.AutomaticBackupDirectory, "synthetic blocker");
        workflow.Confirmed = true;
        await workflow.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(ImportCommitStatus.FailedBeforeCommit, workflow.CommitResult?.Status);
        Assert.True(workflow.CanBack);
        Assert.False(workflow.CanRetryReload);
        Assert.Empty(fixture.Services.Import.ReadBatches(Token));
        Assert.Equal(fixture.Exit.Id, Assert.Single(fixture.Services.Coins.GetAllCoins()).Id);
    }

    [Fact]
    public async Task CommittedReloadFailurePermitsLocalReloadButNeverReapplies()
    {
        using var fixture = new Fixture();
        int applies = 0;
        var workflow = fixture.Workflow(apply: (approval, evidence, references, token) =>
        {
            applies++;
            var committed = fixture.Services.Import.Apply(approval, evidence, references, token);
            return committed with { Status = ImportCommitStatus.CommittedReloadFailed, Portfolio = null };
        });
        await workflow.AnalyzeCommand.ExecuteAsync(null);
        SelectNew(workflow);
        await workflow.ContinueCommand.ExecuteAsync(null);
        workflow.Confirmed = true;
        await workflow.ApplyCommand.ExecuteAsync(null);
        Assert.True(workflow.Committed);
        Assert.True(workflow.CanRetryReload);
        Assert.False(workflow.CanBack);
        await workflow.ApplyCommand.ExecuteAsync(null);
        await workflow.RetryReloadCommand.ExecuteAsync(null);
        Assert.False(workflow.CanRetryReload);
        Assert.Null(workflow.ReloadedSnapshot!.HistoryRecording);
        Assert.Equal(1, applies);
        Assert.Single(fixture.Services.Import.ReadBatches(Token));
    }

    [Fact]
    public async Task CancelDuringReadPreventsReentryAndDoesNotMakeAPlan()
    {
        using var fixture = new Fixture();
        var stream = new BlockingRead();
        int opens = 0;
        var workflow = fixture.Workflow(open: _ =>
        {
            Interlocked.Increment(ref opens);
            return stream;
        });
        var running = workflow.AnalyzeCommand.ExecuteAsync(null);
        await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.True(workflow.IsBusy);
        Assert.False(workflow.AnalyzeCommand.CanExecute(null));
        Assert.Equal(1, opens);
        workflow.CancelCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.False(workflow.IsBusy);
        Assert.Null(workflow.Plan);
        Assert.Equal(fixture.Texts["ImportResultCancelled"], workflow.Notice);
    }

    [Fact]
    public async Task CancelledPickerAndUnreadableFileLeaveTheWizardOnSource()
    {
        using var fixture = new Fixture();
        var cancelled = fixture.Workflow(choose: () => null);
        Assert.Null(cancelled.Path);
        var denied = fixture.Workflow(open: _ => throw new UnauthorizedAccessException());
        await denied.AnalyzeCommand.ExecuteAsync(null);
        Assert.Equal(ImportStep.Source, denied.Step);
        Assert.Null(denied.Plan);
        Assert.Equal(fixture.Texts["ErrorAccessDenied"], denied.Notice);
    }

    [Fact]
    public async Task ManualQuoteRequiresAuthorizationUsesLocalizedExactDecimalsAndClearsToUnavailable()
    {
        using var fixture = new Fixture();
        fixture.Texts.SetLanguage(LocalSettings.BrazilianPortugueseLanguage);
        var editor = new ManualQuoteViewModel(fixture.Services.AssetQuotes, fixture.Texts, "EXIT", [fixture.Exit.Id], null, default, Token)
        { Price = "1,23456789", Source = "Sintética", QuotedAt = "2046-01-03 10:00:00" };
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.False(editor.Saved);
        Assert.Empty(fixture.Services.AssetQuotes.ReadAll());
        editor.Authorized = true;
        await editor.SaveCommand.ExecuteAsync(null);
        var saved = Assert.Single(fixture.Services.AssetQuotes.ReadAll());
        Assert.Equal(1.23456789m, saved.ManualQuote!.PriceUsd);
        Assert.Equal("Sintética", saved.ManualQuote.Source);
        var snapshot = fixture.Services.Portfolio.Load(recordHistory: false);
        Assert.False(snapshot.Market.CanUseApiFeatures("EXIT"));
        var cleared = new ManualQuoteViewModel(fixture.Services.AssetQuotes, fixture.Texts, "EXIT", [fixture.Exit.Id], saved, default, Token)
        { Authorized = true };
        Assert.False(cleared.CanReactivate);
        await cleared.ClearCommand.ExecuteAsync(null);
        Assert.Equal(AssetQuoteMode.ManualOnly, Assert.Single(fixture.Services.AssetQuotes.ReadAll()).Mode);
        Assert.Null(fixture.Services.Portfolio.Load(recordHistory: false).Market.ForSymbol("EXIT").PriceUsd);
        Assert.Equal(0, fixture.Transport.Requests);
    }

    [Fact]
    public async Task ConsolidationNeedsSurvivorAndEachGoalDecisionBeforeConfirmation()
    {
        using var fixture = new Fixture();
        var first = new Coin(0, "NEW", 1, 4, 0);
        var second = new Coin(0, "new", 1, 5, 0);
        fixture.Services.Coins.InsertCoin(first);
        fixture.Services.Coins.InsertCoin(second);
        var goal = fixture.Services.Goals.Create(new(GoalType.PositionValue, 22, PositionId: second.Id));
        var workflow = fixture.Workflow();
        await workflow.AnalyzeCommand.ExecuteAsync(null);
        var row = workflow.Rows.Single(row => row.Asset == "NEW");
        row.Selected = row.MatchScope = true;
        row.Survivor = first.Id;
        await workflow.ContinueCommand.ExecuteAsync(null);
        Assert.Equal(ImportStep.Review, workflow.Step);
        var refreshed = workflow.Rows.Single(row => row.Asset == "NEW");
        Assert.True(refreshed.Plan.Issues.HasFlag(ImportPlanIssue.GoalReviewRequired));
        var decision = Assert.Single(refreshed.Goals);
        decision.Reviewed = decision.Move = true;
        await workflow.ContinueCommand.ExecuteAsync(null);
        Assert.Equal(ImportStep.Confirm, workflow.Step);
        Assert.Equal(ImportAction.Consolidate, Assert.Single(workflow.SelectedChanges).Plan.Action);
        workflow.Confirmed = true;
        await workflow.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(first.Id, fixture.Services.Goals.Get(goal.Id)!.Definition.PositionId);
        Assert.Null(fixture.Services.Coins.GetCoinById(second.Id));
    }

    [Fact]
    public async Task AutomaticReactivationNeedsVerifiedSupportAndAnExplicitAuthorization()
    {
        using var fixture = new Fixture();
        var quote = new ManualUsdQuote(12m, DateTimeOffset.UtcNow, "Synthetic");
        var settings = fixture.Services.AssetQuotes.SetManual("EXIT", quote, [fixture.Exit.Id]);
        var now = DateTimeOffset.UtcNow;
        fixture.Services.Cache.Save([new("EXIT", "EXITUSD", 14, now, now)]);
        var market = fixture.Services.Market.ReadLocalSupport(["EXIT"])["EXIT"];
        var editor = new ManualQuoteViewModel(fixture.Services.AssetQuotes, fixture.Texts, "EXIT",
            [fixture.Exit.Id], settings, market, Token);
        Assert.True(editor.CanReactivate);
        await editor.ReactivateCommand.ExecuteAsync(null);
        Assert.False(editor.Saved);
        editor.Authorized = true;
        await editor.ReactivateCommand.ExecuteAsync(null);
        Assert.True(editor.Saved);
        Assert.True(fixture.Services.Portfolio.Load(false).Market.CanUseApiFeatures("EXIT"));
        Assert.Equal(0, fixture.Transport.Requests);
    }

    private static void SelectNew(ImportWizardViewModel workflow) =>
        workflow.Rows.Single(row => row.Asset == "NEW").Selected = true;

    private sealed class Fixture : IDisposable
    {
        private readonly TemporaryFolder _root = new();
        public LocalizationSource Texts { get; } = new();
        public Offline Transport { get; } = new();
        public DesktopServices Services { get; }
        public Coin Exit { get; }

        public Fixture()
        {
            Services = new DesktopServices(_root.Path, Transport);
            Services.Wallet.InitializeNew();
            Exit = new Coin(0, "EXIT", 1, 8, 0);
            Services.Coins.InsertCoin(Exit);
        }

        public ImportWizardViewModel Workflow(Func<string, Stream>? open = null, Func<string?>? choose = null,
            Func<ImportApproval, PositionReconstructionEvidence, IReadOnlyDictionary<int, BinanceMovementReference>?,
                CancellationToken, ImportCommitResult>? apply = null)
        {
            var workflow = new ImportWizardViewModel(Services.Import, Texts, choose ?? (() => "synthetic.csv"),
                () => Services.Portfolio.Load(recordHistory: false), Token,
                open ?? (_ => new MemoryStream(Encoding.UTF8.GetBytes(Csv))), apply);
            workflow.ChooseFileCommand.Execute(null);
            workflow.Zone = TimeZoneInfo.Utc;
            workflow.Coverage = workflow.Coverages.First(item => item.Value == BinanceCsvCoverage.Partial);
            workflow.StartText = "2046-01-03 00:00:00";
            workflow.EndText = "2046-01-04 00:00:00";
            workflow.Fields.Openings.Add(new() { Asset = "NEW", FromInception = true, CoverageSource = "interval", OpeningSource = "start" });
            workflow.Fields.Openings.Add(new() { Asset = "EXIT", Quantity = "1", Capital = "8", CoverageSource = "interval", OpeningSource = "opening" });
            workflow.Fields.History.Add(new() { Record = "2", Amount = "17", Source = "deposit" });
            return workflow;
        }

        public void Dispose()
        {
            Services.Dispose();
            _root.Dispose();
        }
    }

    private sealed class Offline : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            throw new InvalidOperationException("Unexpected HTTP.");
        }
    }

    private sealed class BlockingRead : MemoryStream
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
