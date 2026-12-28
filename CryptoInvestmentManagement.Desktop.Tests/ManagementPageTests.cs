using System.Net;
using System.Net.Http;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Desktop.ViewModels;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Domain.History;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.MarketData;
using Xunit;

namespace CryptoInvestmentManagement.Desktop.Tests;

public sealed class ManagementPageTests
{
    [Fact]
    public void GoalDraftUsesOriginalIntentWhenChangingLanguage()
    {
        var texts = new LocalizationSource();
        var editor = new GoalEditor(texts, [], null) { Desired = "1,2.5" };
        texts.SetLanguage(LocalSettings.BrazilianPortugueseLanguage);
        editor.Relocalize();
        Assert.Null(editor.ReadDraft());
        editor.Desired = "1.250";
        Assert.Equal(1.25m, editor.ReadDraft()!.Desired);
        editor.Relocalize();
        Assert.Equal("1,25", editor.Desired);
        texts.SetLanguage(LocalSettings.EnglishLanguage);
        editor.Relocalize();
        Assert.Equal("1.25", editor.Desired);
    }

    [Fact]
    public async Task GoalsIntegrateEveryScopeAndKeepAnOrphanEditable()
    {
        using var root = new TemporaryFolder();
        using var services = new DesktopServices(root.Path, new Offline());
        services.Wallet.InitializeNew();
        var coin = new Coin(0, "BTC", 2m, 100m, 110m);
        services.Coins.InsertCoin(coin);
        var now = DateTimeOffset.UtcNow;
        services.Cache.Save([new MarketPrice("BTC", "BTCUSD", 60m, now, now)]);
        var locale = new LocalizationSource();
        var dialogs = new ManagementStub();
        using var portfolio = new PortfolioViewModel(services, locale, new NoPositionDialogs());
        var shell = new MainViewModel(services.Settings, locale, portfolio, dialogs: dialogs);
        await portfolio.InitializeAsync(new LocalSettings(AutoRefreshEnabled: false));
        var goals = shell.Goals;
        await goals.ReloadCommand.ExecuteAsync(null);
        var migrated = Assert.Single(goals.Rows);
        Assert.True(migrated.Goal.IsLegacy);
        Assert.True(migrated.IsAchieved);
        goals.SelectedGoal = migrated;
        goals.EditCommand.Execute(null);
        goals.Editor!.Desired = "130";
        await goals.SaveCommand.ExecuteAsync(null);
        Assert.Equal(130m, services.Coins.GetCoinById(coin.Id)!.TargetProfitPrice);

        foreach (var type in Enum.GetValues<GoalType>())
        {
            goals.AddCommand.Execute(null);
            var editor = goals.Editor!;
            editor.Type = type;
            editor.Desired = "200,125";
            editor.Name = type.ToString();
            editor.Asset = type == GoalType.AssetQuote ? "UNKNOWN" : "BTC";
            editor.PositionId = coin.Id;
            await goals.SaveCommand.ExecuteAsync(null);
            Assert.Null(goals.Editor);
        }
        Assert.Equal(10, services.Goals.GetAll().Count);
        Assert.All(services.Goals.GetAll().Where(goal => !goal.IsLegacy),
            goal => Assert.Equal(200.125m, goal.Definition.Desired));
        goals.Filter = GoalFilter.Asset;
        Assert.Equal(3, goals.Rows.Count);
        var unavailable = Assert.Single(goals.Rows, row => row.Goal.Definition.Type == GoalType.AssetQuote);
        Assert.False(unavailable.HasProgress);

        await portfolio.RunWalletOperationAsync(() => services.Coins.DeleteCoin(coin.Id), true, true);
        goals.Filter = GoalFilter.Position;
        Assert.Equal(4, goals.Rows.Count);
        Assert.All(goals.Rows, row => Assert.Equal(GoalState.MissingPosition, row.Evaluation.State));
        goals.SelectedGoal = goals.Rows.First(row => row.Goal.IsLegacy);
        goals.EditCommand.Execute(null);
        Assert.Contains(goals.Editor!.Positions, option => option.Id == coin.Id);
        goals.Editor.Name = "Orphan";
        await goals.SaveCommand.ExecuteAsync(null);
        goals.SelectedGoal = goals.Rows.First(row => row.Goal.Definition.Name == "Orphan");
        await goals.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(10, services.Goals.GetAll().Count);
        dialogs.Approve = true;
        await goals.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(9, services.Goals.GetAll().Count);
    }

    [Fact]
    public async Task HistoryFiltersRetainMissingDaysAndCanBeReadWithRecordingOff()
    {
        using var root = new TemporaryFolder();
        using var services = new DesktopServices(root.Path, new Offline());
        services.Wallet.InitializeNew();
        services.Coins.InsertCoin(new Coin(0, "BTC", 2m, 100m, 0m));
        var day = DateOnly.FromDateTime(DateTime.Today.AddDays(-3));
        Record(services, day, 120m);
        Record(services, day.AddDays(2), null);
        var texts = new LocalizationSource();
        var navigated = false;
        var model = new HistoryViewModel(texts, services, () => false, () => navigated = true)
        {
            Period = HistoryPeriod.Custom,
            From = day.ToDateTime(TimeOnly.MinValue),
            Through = day.AddDays(2).ToDateTime(TimeOnly.MinValue)
        };

        await model.RefreshCommand.ExecuteAsync(null);
        Assert.True(model.HistoryDisabled);
        Assert.Equal(new[] { day, day.AddDays(2) }, model.Points.Select(point => point.Date));
        Assert.Null(model.Points.Last().For(HistoryMetric.Value));
        Assert.Equal(100m, model.Points.Last().For(HistoryMetric.Invested));
        await model.ShowDetailsCommand.ExecuteAsync(null);
        Assert.Single(model.Details);
        await model.UsePositionCommand.ExecuteAsync(null);
        Assert.Equal(HistoryScope.Position, model.Scope);
        Assert.Equal(2, model.Points.Count);
        model.Scope = HistoryScope.Asset;
        model.Reference = "btc";
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(2, model.Points.Count);
        model.GoToSettingsCommand.Execute(null);
        Assert.True(navigated);
    }

    [Fact]
    public async Task RestoreCancelsInFlightQuotesAndRefreshesViewsAndHistoryOnlyAfterConfirmation()
    {
        using var root = new TemporaryFolder();
        var network = new PendingTransport();
        using var services = new DesktopServices(root.Path, network);
        services.Wallet.InitializeNew();
        services.Coins.InsertCoin(new Coin(0, "BTC", 2m, 100m, 0m));
        services.Goals.Create(new GoalDraft(GoalType.PortfolioValue, 500m, Name: "Restored"));
        var day = DateOnly.FromDateTime(DateTime.Today.AddDays(-2));
        Record(services, day, 120m);
        var path = Path.Combine(root.Path, "backup.db");
        var dialogs = new ManagementStub { Destination = path, Source = path };
        var texts = new LocalizationSource();
        using var portfolio = new PortfolioViewModel(services, texts, new NoPositionDialogs());
        var shell = new MainViewModel(services.Settings, texts, portfolio, dialogs: dialogs);
        await portfolio.InitializeAsync(new LocalSettings(AutoRefreshEnabled: false));
        await network.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await shell.Settings.CreateBackupCommand.ExecuteAsync(null);
        Assert.True(File.Exists(path));
        Assert.Equal(texts["BackupCreated"], shell.Settings.StorageMessage);
        Assert.Equal(Path.GetFileName(path), shell.Settings.BackupFileName);

        services.Coins.InsertCoin(new Coin(0, "OTHER", 2m, 120m, 0m));
        services.Goals.Create(new GoalDraft(GoalType.AssetQuote, 60m, "OTHER"));
        var prior = portfolio.Snapshot!;
        await shell.Settings.RestoreBackupCommand.ExecuteAsync(null);
        Assert.Equal(2, services.Coins.GetAllCoins().Count);
        dialogs.Approve = true;
        await shell.Settings.RestoreBackupCommand.ExecuteAsync(null);
        Assert.False(shell.Goals.IsBusy);
        await network.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(services.Portfolio.IsCurrent(prior));
        Assert.Single(portfolio.Rows);
        Assert.Single(services.Goals.GetAll());
        Assert.Single(services.History.GetSeries());

        shell.Settings.HistoryEnabled = true;
        Assert.True(services.Settings.Load().Settings.PortfolioHistoryEnabled);
        shell.Settings.HistoryEnabled = false;
        Assert.Single(services.History.GetSeries());
        dialogs.Approve = false;
        await shell.Settings.ClearHistoryCommand.ExecuteAsync(null);
        Assert.Single(services.History.GetSeries());
        dialogs.Approve = true;
        await shell.Settings.ClearHistoryCommand.ExecuteAsync(null);
        Assert.Empty(services.History.GetSeries());
    }

    [Fact]
    public void DeveloperProfileOpensOnlyOnCommandAndReportsBrowserFailures()
    {
        using var root = new TemporaryFolder();
        using var services = new DesktopServices(root.Path, new PendingTransport());
        var dialogs = new ManagementStub();
        var texts = new LocalizationSource();
        using var portfolio = new PortfolioViewModel(services, texts, new NoPositionDialogs());
        var settings = new MainViewModel(services.Settings, texts, portfolio, dialogs: dialogs).Settings;

        Assert.Equal("Gustavo Mariano", settings.DeveloperName);
        Assert.Empty(dialogs.ProfileRequests);
        settings.OpenDeveloperProfileCommand.Execute(null);
        var requested = Assert.Single(dialogs.ProfileRequests);
        Assert.Equal("https://www.linkedin.com/in/gustavo-mariano/", requested.AbsoluteUri);
        Assert.False(settings.HasDeveloperProfileError);

        dialogs.BrowserUnavailable = true;
        settings.OpenDeveloperProfileCommand.Execute(null);
        Assert.True(settings.HasDeveloperProfileError);

        dialogs.BrowserUnavailable = false;
        settings.OpenDeveloperProfileCommand.Execute(null);
        Assert.False(settings.HasDeveloperProfileError);
    }

    private static void Record(DesktopServices services, DateOnly day, decimal? value)
    {
        var at = new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
        var summary = new HistorySummary(day, at, 0, 100m, value, value.HasValue ? 20m : null,
            value.HasValue ? 20m : null, value, 1, value.HasValue ? 1 : 0,
            value.HasValue ? HistoryCoverage.Complete : HistoryCoverage.Unavailable, false);
        var position = new HistoricalPosition(1, "BTC", value.HasValue ? "BTCUSD" : null, 2m, 100m, 50m,
            value.HasValue ? 60m : null, value, summary.ProfitUsd, summary.ReturnPercentage,
            value.HasValue ? HistoryQuoteState.Cached : HistoryQuoteState.Unavailable,
            value.HasValue ? at : null, false);
        new HistoryStore(services.Wallet).Record(new HistorySnapshot(summary, [position]), at.UtcTicks);
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    private sealed class PendingTransport : HttpMessageHandler
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(() => Cancelled.TrySetResult());
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException();
        }
    }

    private sealed class ManagementStub : IManagementDialogs
    {
        public bool Approve { get; set; }
        public string? Destination { get; init; }
        public string? Source { get; init; }
        public List<Uri> ProfileRequests { get; } = [];
        public bool BrowserUnavailable { get; set; }
        public string? ChooseBackupDestination() => Destination;
        public string? ChooseBackupSource() => Source;
        public bool Confirm(string titleKey, string detail, string noticeKey, string actionKey, string automationId) => Approve;
        public void OpenFolder(string path) => throw new InvalidOperationException();
        public void OpenExternalLink(Uri address)
        {
            if (BrowserUnavailable)
                throw new System.ComponentModel.Win32Exception();
            ProfileRequests.Add(address);
        }
    }

    private sealed class NoPositionDialogs : IPortfolioDialogs
    {
        public Coin? EditPosition(Coin? existing, Func<string?, QuoteStatus> quote) => null;
        public bool ConfirmDelete(Coin position) => false;
        public ExportDestination? ChooseExportDestination() => null;
    }
}
