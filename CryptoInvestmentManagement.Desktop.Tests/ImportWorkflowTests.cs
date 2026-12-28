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
        "synthetic,2046-01-03 10:00:00,Spot,Transaction Buy,NEW,2,\n" +
        "synthetic,2046-01-03 10:00:00,Spot,Transaction Spend,USD,-17,\n" +
        "synthetic,2046-01-03 10:01:00,Spot,Transaction Buy,EXIT,1,\n" +
        "synthetic,2046-01-03 10:01:00,Spot,Transaction Spend,USD,-8,\n" +
        "synthetic,2046-01-03 10:02:00,Spot,Withdraw,EXIT,-1,\n" +
        "synthetic,2046-01-03 10:03:00,Spot,Deposit,PENDING,2,";
    private static CancellationToken Token => TestContext.Current.CancellationToken;


    [Fact]
    public async Task SelectingCsvBacksUpAndCommitsWithoutReviewIncludingUnknownCostAndRemoval()
    {
        using var fixture = new Fixture();
        var workflow = fixture.Workflow();
        await workflow.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal(ImportCommitStatus.Applied, workflow.CommitResult?.Status);
        Assert.True(File.Exists(workflow.BackupPath));
        Assert.True(workflow.Committed);
        Assert.Null(workflow.ReloadedSnapshot!.HistoryRecording);
        Assert.Equal(new ImportOutcomeCounts(2, 0, 1, 0, 0, 1, 0), workflow.CommitResult!.Counts);
        Assert.Null(fixture.Services.Coins.GetCoinById(fixture.Exit.Id));
        Assert.Null(fixture.Services.Coins.GetAllCoins().Single(coin => coin.Symbol == "PENDING").AmountInvested);
        await workflow.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal(ImportCommitStatus.NoChanges, workflow.CommitResult?.Status);
        Assert.True(workflow.Committed);
        Assert.NotNull(workflow.ReloadedSnapshot);
        Assert.Equal(0, fixture.Transport.Requests);
    }

    [Fact]
    public async Task DifferentOverlappingCsvReplacesTotalsAndPreservesLocalPosition()
    {
        using var fixture = new Fixture();
        var csv = Csv;
        var workflow = fixture.Workflow(open: _ => new MemoryStream(Encoding.UTF8.GetBytes(csv)));
        await workflow.ChooseFileCommand.ExecuteAsync(null);
        var first = fixture.Services.Coins.GetAllCoins().Single(coin => coin.Symbol == "NEW");
        var local = new Coin(0, "LOCAL", 1, 5, 0);
        fixture.Services.Coins.InsertCoin(local);
        csv = Csv.Replace("USD,-17", "USD,-19", StringComparison.Ordinal);
        await workflow.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal(ImportCommitStatus.Applied, workflow.CommitResult?.Status);
        Assert.Equal(19m, fixture.Services.Coins.GetCoinById(first.Id)!.AmountInvested);
        Assert.Equal(2m, fixture.Services.Coins.GetCoinById(first.Id)!.Quantity);
        Assert.Equal(5m, fixture.Services.Coins.GetCoinById(local.Id)!.AmountInvested);
    }

    [Fact]
    public async Task FailedBackupIsReportedBeforeCommit()
    {
        using var fixture = new Fixture();
        var workflow = fixture.Workflow();
        File.WriteAllText(fixture.Services.Wallet.AutomaticBackupDirectory, "synthetic blocker");
        await workflow.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal(ImportCommitStatus.FailedBeforeCommit, workflow.CommitResult?.Status);
        Assert.False(workflow.CanRetryReload);
        Assert.Equal(fixture.Exit.Id, Assert.Single(fixture.Services.Coins.GetAllCoins()).Id);
    }

    [Fact]
    public async Task CommittedReloadFailurePermitsLocalReloadButNeverReapplies()
    {
        using var fixture = new Fixture();
        int applies = 0;
        var workflow = fixture.Workflow(apply: (source, token) =>
        {
            applies++;
            var committed = fixture.Services.Import.ApplyAutomatically(source, token);
            return Task.FromResult(committed with { Status = ImportCommitStatus.CommittedReloadFailed, Portfolio = null });
        });
        await workflow.ChooseFileCommand.ExecuteAsync(null);
        Assert.True(workflow.Committed);
        Assert.True(workflow.CanRetryReload);
        await workflow.RetryReloadCommand.ExecuteAsync(null);
        Assert.False(workflow.CanRetryReload);
        Assert.Null(workflow.ReloadedSnapshot!.HistoryRecording);
        Assert.Equal(1, applies);
    }

    [Fact]
    public async Task CancelDuringReadPreventsReentryAndDoesNotWrite()
    {
        using var fixture = new Fixture();
        var stream = new BlockingRead();
        int opens = 0;
        var workflow = fixture.Workflow(open: _ =>
        {
            Interlocked.Increment(ref opens);
            return stream;
        });
        var running = workflow.ChooseFileCommand.ExecuteAsync(null);
        await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.True(workflow.IsBusy);
        Assert.False(workflow.ChooseFileCommand.CanExecute(null));
        Assert.Equal(1, opens);
        workflow.CancelCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.False(workflow.IsBusy);
        Assert.Null(workflow.CommitResult);
        Assert.Equal(fixture.Texts["ImportResultCancelled"], workflow.Notice);
    }

    [Fact]
    public async Task CancelledPickerAndUnreadableFileDoNotWrite()
    {
        using var fixture = new Fixture();
        var cancelled = fixture.Workflow(choose: () => null);
        await cancelled.ChooseFileCommand.ExecuteAsync(null);
        Assert.Null(cancelled.Path);
        var denied = fixture.Workflow(open: _ => throw new UnauthorizedAccessException());
        await denied.ChooseFileCommand.ExecuteAsync(null);
        Assert.Null(denied.CommitResult);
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
    public async Task AutomaticConsolidationKeepsLegacySurvivorAndMovesCompatibleGoal()
    {
        using var fixture = new Fixture();
        var first = new Coin(0, "NEW", 1, 4, 20);
        var second = new Coin(0, "new", 1, 5, 0);
        fixture.Services.Coins.InsertCoin(first);
        fixture.Services.Coins.InsertCoin(second);
        var goal = fixture.Services.Goals.Create(new(GoalType.PositionValue, 22, PositionId: second.Id));
        var workflow = fixture.Workflow();
        await workflow.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal(ImportCommitStatus.Applied, workflow.CommitResult?.Status);
        Assert.Equal(1, workflow.CommitResult!.Counts!.Consolidated);
        Assert.Equal(first.Id, fixture.Services.Goals.Get(goal.Id)!.Definition.PositionId);
        Assert.Null(fixture.Services.Coins.GetCoinById(second.Id));
    }

    [Fact]
    public async Task ChoosingCsvCalculatesAverageAndReportsTheResult()
    {
        using var fixture = new Fixture();
        var workflow = fixture.Workflow();
        await workflow.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal(ImportCommitStatus.Applied, workflow.CommitResult?.Status);
        Assert.Equal(8.5m, fixture.Services.Coins.GetAllCoins().Single(coin => coin.Symbol == "NEW").AveragePurchaseValue);
        Assert.NotEmpty(workflow.Summary);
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
            Func<PreparedImport, CancellationToken, Task<ImportCommitResult>>? apply = null)
        {
            open ??= _ => new MemoryStream(Encoding.UTF8.GetBytes(Csv));
            var workflow = new ImportWizardViewModel(Services.Import, Texts, choose ?? (() => "synthetic.csv"),
                () => Services.Portfolio.Load(recordHistory: false), Token, open, apply);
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
