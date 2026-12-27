using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using CryptoInvestmentManagement.Mobile.Views;
using CryptoInvestmentManagement.Services.Portfolio;
using CryptoInvestmentManagement.Services.Diagnostics;

namespace CryptoInvestmentManagement.Mobile;

public partial class AppShell : Shell
{
    private readonly TabBar _tabs = new();
    private readonly MobilePreferences _preferences;
    private readonly MobileServices _services;
    private readonly PortfolioState _portfolio;

    internal AppShell(MobilePreferences preferences, MobileServices services, PortfolioState portfolio)
    {
        _preferences = preferences;
        _services = services;
        _portfolio = portfolio;
        InitializeComponent();
        var data = new DataManagementViewModel(preferences, portfolio, services, () => CurrentPage);
        foreach (var destination in Destinations.All)
        {
            var tab = new Tab { Route = destination.Route, Icon = destination.Icon, Title = preferences.Text(destination.Key) };
            tab.Items.Add(new ShellContent
            {
                Route = destination.Route + "-home",
                ContentTemplate = new DataTemplate(() => destination.Key switch
                {
                    "Portfolio" => new PortfolioPage(new PortfolioViewModel(preferences, portfolio, services,
                        AddPositionAsync, ShowPositionAsync, ShowAllocationAsync, data,
                        () => Navigation.PushAsync(new BinanceImportPage(_preferences, _services)))),
                    "Settings" => new SettingsPage(new SettingsViewModel(preferences, services, data)),
                    "Simulators" => new SimulatorsPage(preferences, portfolio),
                    "Goals" => new GoalsPage(preferences, services, portfolio),
                    "History" => new HistoryPage(preferences, services, portfolio, () => GoToAsync("//settings/settings-home")),
                    _ => throw new ArgumentOutOfRangeException(nameof(destination))
                })
            });
            _tabs.Items.Add(tab);
        }

        Items.Add(_tabs);
        preferences.PropertyChanged += (_, _) =>
        {
            for (int index = 0; index < Destinations.All.Count; index++)
                _tabs.Items[index].Title = preferences.Text(Destinations.All[index].Key);
        };
    }

    private Task AddPositionAsync() => _portfolio.Snapshot is { } snapshot
        ? ShowEditorAsync(null, snapshot) : Task.CompletedTask;

    private async Task ShowPositionAsync(int id)
    {
        if (PortfolioPresentation.Find(_portfolio.Snapshot, id) is null)
            return;

        var page = new PositionDetailsPage(_portfolio);
        var model = new PositionDetailsViewModel(id, _preferences, _portfolio, _services, ShowEditorAsync,
            symbol => page.DisplayAlertAsync(_preferences.Text("PositionDeleteTitle"),
                string.Format(_preferences.Culture, _preferences.Text("PositionDeletePrompt"), symbol),
                _preferences.Text("PositionDelete"), _preferences.Text("PositionCancel")),
            () => CloseAsync(page), ShowManualQuoteAsync);
        page.BindingContext = model;
        await Navigation.PushAsync(page);
    }

    private async Task ShowManualQuoteAsync(PositionValuation row)
    {
        if (MarketPrice.NormalizeSymbol(row.Symbol) is not { } symbol)
            return;
        try
        {
            var token = _services.ImportForeground;
            var (ids, settings, support) = await Task.Run(() =>
                (_services.Coins.GetAllCoins().Where(item => MarketPrice.NormalizeSymbol(item.Symbol) == symbol)
                    .Select(item => item.Id).ToArray(),
                 _services.AssetQuotes.ReadAll().FirstOrDefault(item => item.Symbol == symbol),
                 _services.Market.ReadLocalSupport([symbol]).GetValueOrDefault(symbol)), token);
            if (!token.IsCancellationRequested && ids.Length > 0)
                await Navigation.PushAsync(new MobileManualQuotePage(_preferences,
                    new ManualQuoteViewModel(_services.AssetQuotes, _preferences, symbol, ids, settings, support,
                        run: change => Task.Run(() => _services.WriteAssetQuoteAsync(change)))));
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            await CurrentPage.DisplayAlertAsync(_preferences["ManualTitle"],
                _preferences.Describe(OperationFailure.FromException(error).Kind), _preferences["PositionCancel"]);
        }
    }

    private async Task ShowEditorAsync(PositionValuation? row, PortfolioSnapshot snapshot)
    {
        var page = new PositionEditorPage();
        var original = row is null ? null : new Coin(row.Id, row.Symbol, row.Quantity, row.AmountInvested, row.TargetProfitPrice);
        page.BindingContext = new PositionEditorViewModel(_preferences, _services, snapshot, original, () => CloseAsync(page));
        await Navigation.PushAsync(page);
    }

    private Task ShowAllocationAsync(IReadOnlyList<AllocationItem> items) =>
        Navigation.PushAsync(new AllocationPage(_preferences.Text("PortfolioAllocation"), items));

    private async Task CloseAsync(Page page)
    {
        if (ReferenceEquals(CurrentPage, page))
            await Navigation.PopAsync();
    }

    protected override bool OnBackButtonPressed()
    {
        var initial = _tabs.Items[0];
        if (_tabs.CurrentItem is { } section && section != initial && section.Navigation.NavigationStack.Count <= 1)
        {
            _tabs.CurrentItem = initial;
            return true;
        }

        return base.OnBackButtonPressed();
    }
}
