using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using CryptoInvestmentManagement.Mobile.Views;

namespace CryptoInvestmentManagement.Mobile;

public partial class AppShell : Shell
{
    private readonly TabBar _tabs = new();

    internal AppShell(MobilePreferences preferences, MobileServices services, PortfolioState portfolio)
    {
        InitializeComponent();
        foreach (var destination in Destinations.All)
        {
            var tab = new Tab { Route = destination.Route, Icon = destination.Icon, Title = preferences.Text(destination.Key) };
            tab.Items.Add(new ShellContent
            {
                Route = destination.Route + "-home",
                ContentTemplate = new DataTemplate(() => destination.Key == "Settings"
                    ? new SettingsPage(new SettingsViewModel(preferences, services))
                    : new WorkspacePage(new WorkspaceViewModel(preferences, destination, portfolio)))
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
