using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Navigation;
using CryptoInvestmentManagement.Desktop.ViewModels;
using CryptoInvestmentManagement.Infra.Settings;
using Xunit;

namespace CryptoInvestmentManagement.Desktop.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public void NavigationBeginsAtPortfolioAndSelectsExactlyOneOfFivePages()
    {
        using var root = new TemporaryFolder();
        var path = Path.Combine(root.Path, "settings.json");
        var shell = new MainViewModel(new LocalSettingsStore(path), new LocalizationSource());

        Assert.Equal(NavigationDestination.Portfolio, shell.CurrentDestination);
        Assert.True(shell.IsPortfolioSelected);
        Assert.IsType<PortfolioViewModel>(shell.CurrentPage);

        Navigate<SimulatorsViewModel>(NavigationDestination.Simulators);
        Navigate<GoalsViewModel>(NavigationDestination.Goals);
        Navigate<HistoryViewModel>(NavigationDestination.History);
        Navigate<SettingsViewModel>(NavigationDestination.Settings);
        Navigate<PortfolioViewModel>(NavigationDestination.Portfolio);
        shell.Settings.SelectThemeCommand.Execute(DesktopTheme.Dark);
        shell.Settings.SelectLanguageCommand.Execute(LocalSettings.EnglishLanguage);
        Assert.False(File.Exists(path));

        void Navigate<T>(NavigationDestination route)
        {
            shell.NavigateCommand.Execute(route);
            Assert.Equal(route, shell.CurrentDestination);
            Assert.IsType<T>(shell.CurrentPage);
            Assert.Single(new[] { shell.IsPortfolioSelected, shell.IsSimulatorsSelected, shell.IsGoalsSelected,
                shell.IsHistorySelected, shell.IsSettingsSelected }, selected => selected);
        }
    }

    [Fact]
    public void NativeSelectionBindingsNavigateAndSaveThroughTheSameCommands()
    {
        using var root = new TemporaryFolder();
        var store = new LocalSettingsStore(Path.Combine(root.Path, "settings.json"));
        var shell = new MainViewModel(store, new LocalizationSource());

        shell.IsGoalsSelected = true;
        shell.IsPortfolioSelected = false;
        Assert.IsType<GoalsViewModel>(shell.CurrentPage);
        shell.IsSettingsSelected = true;
        Assert.Same(shell.Settings, shell.CurrentPage);

        shell.Settings.IsLightTheme = true;
        shell.Settings.IsDarkTheme = false;
        shell.Settings.IsPortuguese = true;
        shell.Settings.IsEnglish = false;
        shell.Settings.IsSidebarExpanded = false;

        var saved = store.Load().Settings;
        Assert.Equal(DesktopTheme.Light, saved.Theme);
        Assert.Equal(LocalSettings.BrazilianPortugueseLanguage, saved.Language);
        Assert.False(saved.IsSidebarExpanded);
    }

    [Fact]
    public void CommandsPersistThemeLanguageAndSidebarWithoutOverwritingConcurrentCoreChanges()
    {
        using var root = new TemporaryFolder();
        var store = new LocalSettingsStore(Path.Combine(root.Path, "settings.json"));
        var initial = new LocalizationSource();
        var shell = new MainViewModel(store, initial);
        Assert.True(shell.IsDarkTheme);
        Assert.True(shell.IsEnglish);
        Assert.True(shell.IsSidebarExpanded);

        store.Update(settings => settings with
        {
            AutoRefreshEnabled = false, AutoRefreshMinutes = 30, PortfolioHistoryEnabled = true
        });
        shell.Settings.SelectThemeCommand.Execute(DesktopTheme.Light);
        shell.Settings.SelectLanguageCommand.Execute(LocalSettings.BrazilianPortugueseLanguage);
        shell.Settings.ToggleMenuCommand.Execute(null);

        Assert.True(shell.Settings.IsLightTheme);
        Assert.True(shell.Settings.IsPortuguese);
        Assert.False(shell.Settings.IsSidebarExpanded);
        Assert.Equal("Expandir menu de navegação", shell.Settings.SidebarToggleText);

        var nextLocale = new LocalizationSource();
        var reopened = new MainViewModel(store, nextLocale);
        Assert.True(reopened.IsLightTheme);
        Assert.True(reopened.IsPortuguese);
        Assert.False(reopened.IsSidebarExpanded);
        Assert.Equal("Pronto", reopened.StatusText);
        Assert.Equal("Carteira", nextLocale["Portfolio"]);

        var saved = store.Load().Settings;
        Assert.False(saved.AutoRefreshEnabled);
        Assert.Equal(30, saved.AutoRefreshMinutes);
        Assert.True(saved.PortfolioHistoryEnabled);
    }

    [Fact]
    public void NewerSettingsAreProtectedAndAnAppearanceChangeCanApplyForTheSession()
    {
        using var root = new TemporaryFolder();
        var path = Path.Combine(root.Path, "settings.json");
        const string newerSettings = """{"version":99,"theme":"ultraviolet"}""";
        File.WriteAllText(path, newerSettings);
        var localization = new LocalizationSource();
        var shell = new MainViewModel(new LocalSettingsStore(path), localization);

        Assert.True(shell.IsDarkTheme);
        Assert.Equal(localization["SettingsNewer"], shell.PreferenceNotice);

        shell.Settings.SelectThemeCommand.Execute(DesktopTheme.Light);
        Assert.True(shell.IsLightTheme);
        Assert.Equal(localization["SettingsNotSaved"], shell.StatusText);
        Assert.Equal(newerSettings, File.ReadAllText(path));
    }

    [Fact]
    public void InvalidAppearanceDefaultsSafelyAndKeepsValidLegacyAndLanguagePreferences()
    {
        using var root = new TemporaryFolder();
        var path = Path.Combine(root.Path, "settings.json");
        const string invalid = """
            {"version":1,"autoRefreshEnabled":false,"autoRefreshMinutes":15,"portfolioHistoryEnabled":true,
             "theme":"ultraviolet","language":"pt-BR","isSidebarExpanded":false}
            """;
        File.WriteAllText(path, invalid);
        var store = new LocalSettingsStore(path);
        var locale = new LocalizationSource();
        var shell = new MainViewModel(store, locale);

        Assert.True(shell.IsDarkTheme);
        Assert.True(shell.IsPortuguese);
        Assert.False(shell.IsSidebarExpanded);
        Assert.Equal(locale["SettingsFallback"], shell.StatusText);
        Assert.Equal(invalid, File.ReadAllText(path));

        shell.Settings.SelectThemeCommand.Execute(DesktopTheme.Light);
        Assert.Equal("Pronto", shell.StatusText);
        var updated = store.Load();
        Assert.Equal(SettingsLoadState.Loaded, updated.State);
        Assert.Equal(DesktopTheme.Light, updated.Settings.Theme);
        Assert.Equal(15, updated.Settings.AutoRefreshMinutes);
        Assert.True(updated.Settings.PortfolioHistoryEnabled);
    }
}
