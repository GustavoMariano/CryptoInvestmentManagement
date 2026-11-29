using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Navigation;
using CryptoInvestmentManagement.Desktop.Services;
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
        using var composition = new ShellComposition(root.Path, new LocalSettingsStore(path), new LocalizationSource());
        var shell = composition.Shell;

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
        using var composition = new ShellComposition(root.Path, store, new LocalizationSource());
        var shell = composition.Shell;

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
        using var composition = new ShellComposition(root.Path, store, initial);
        var shell = composition.Shell;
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
        using var nextComposition = new ShellComposition(root.Path, store, nextLocale);
        var reopened = nextComposition.Shell;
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
        using var composition = new ShellComposition(root.Path, new LocalSettingsStore(path), localization);
        var shell = composition.Shell;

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
        using var composition = new ShellComposition(root.Path, store, locale);
        var shell = composition.Shell;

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

    [Fact]
    public void AutoRefreshControlsPersistOnlySupportedIntervalsAndKeepOtherPreferences()
    {
        using var root = new TemporaryFolder();
        var store = new LocalSettingsStore(Path.Combine(root.Path, "settings.json"));
        store.Save(new LocalSettings(PortfolioHistoryEnabled: true) { Theme = DesktopTheme.Light });
        using var composition = new ShellComposition(root.Path, store, new LocalizationSource());
        var settings = composition.Shell.Settings;

        Assert.True(settings.IsAutoRefreshEnabled);
        Assert.Equal(new[] { 5, 15, 30 }, settings.AutoRefreshIntervals);
        settings.AutoRefreshMinutes = 15;
        settings.AutoRefreshMinutes = 7;
        settings.IsAutoRefreshEnabled = false;

        var saved = store.Load().Settings;
        Assert.False(saved.AutoRefreshEnabled);
        Assert.Equal(15, saved.AutoRefreshMinutes);
        Assert.Equal(DesktopTheme.Light, saved.Theme);
        Assert.True(saved.PortfolioHistoryEnabled);
    }

    private sealed class ShellComposition : IDisposable
    {
        private readonly DesktopServices _services;

        public ShellComposition(string root, LocalSettingsStore store, LocalizationSource localization)
        {
            _services = new DesktopServices(root);
            var dialogs = new PortfolioDialogs(() => null, localization);
            Shell = new MainViewModel(store, localization, new PortfolioViewModel(_services, localization, dialogs));
        }

        public MainViewModel Shell { get; }

        public void Dispose()
        {
            Shell.Portfolio.Dispose();
            _services.Dispose();
        }
    }
}
