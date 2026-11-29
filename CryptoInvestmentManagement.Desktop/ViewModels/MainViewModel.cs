using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Navigation;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.Diagnostics;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly LocalSettingsStore _store;
    private readonly LocalizationSource _localization;
    private readonly LocalDiagnosticLog? _diagnostics;
    private readonly SimulatorsViewModel _simulators = new();
    private readonly GoalsViewModel _goals = new();
    private readonly HistoryViewModel _history = new();
    private LocalSettings _preferences;
    private NavigationDestination _currentDestination;
    private string? _noticeKey;

    public MainViewModel(LocalSettingsStore store, LocalizationSource localization, PortfolioViewModel portfolio,
        LocalDiagnosticLog? diagnostics = null)
    {
        _store = store;
        _localization = localization;
        _diagnostics = diagnostics;
        Portfolio = portfolio;
        var loaded = store.Load();
        _preferences = loaded.Settings;
        _localization.SetLanguage(_preferences.Language);
        _noticeKey = loaded.State switch
        {
            SettingsLoadState.Invalid => "SettingsFallback",
            SettingsLoadState.Unsupported => "SettingsNewer",
            SettingsLoadState.Unavailable => "SettingsUnavailable",
            _ => null
        };
        if (_noticeKey is not null)
            _diagnostics?.TryWrite(DiagnosticEvent.SettingsRead, loaded.Cause, reason: (int)loaded.State);
        Settings = new SettingsViewModel(this);
    }

    public SettingsViewModel Settings { get; }
    public PortfolioViewModel Portfolio { get; }
    public LocalSettings Preferences => _preferences;
    public DesktopTheme Theme => _preferences.Theme;
    public string Language => _preferences.Language;
    public bool IsSidebarExpanded => _preferences.IsSidebarExpanded;
    public bool IsDarkTheme => Theme == DesktopTheme.Dark;
    public bool IsLightTheme => Theme == DesktopTheme.Light;
    public bool IsEnglish => Language == LocalSettings.EnglishLanguage;
    public bool IsPortuguese => Language == LocalSettings.BrazilianPortugueseLanguage;
    public string SidebarToggleText => _localization[IsSidebarExpanded ? "CollapseSidebar" : "ExpandSidebar"];
    public string? PreferenceNotice => _noticeKey is { } key ? _localization[key] : null;
    public string StatusText => PreferenceNotice ?? _localization["StatusReady"];

    public NavigationDestination CurrentDestination => _currentDestination;

    public object CurrentPage => CurrentDestination switch
    {
        NavigationDestination.Simulators => _simulators,
        NavigationDestination.Goals => _goals,
        NavigationDestination.History => _history,
        NavigationDestination.Settings => Settings,
        _ => Portfolio
    };

    public bool IsPortfolioSelected
    {
        get => CurrentDestination == NavigationDestination.Portfolio;
        set => SelectPage(value, NavigationDestination.Portfolio);
    }

    public bool IsSimulatorsSelected
    {
        get => CurrentDestination == NavigationDestination.Simulators;
        set => SelectPage(value, NavigationDestination.Simulators);
    }

    public bool IsGoalsSelected
    {
        get => CurrentDestination == NavigationDestination.Goals;
        set => SelectPage(value, NavigationDestination.Goals);
    }

    public bool IsHistorySelected
    {
        get => CurrentDestination == NavigationDestination.History;
        set => SelectPage(value, NavigationDestination.History);
    }

    public bool IsSettingsSelected
    {
        get => CurrentDestination == NavigationDestination.Settings;
        set => SelectPage(value, NavigationDestination.Settings);
    }

    private void SelectPage(bool selected, NavigationDestination destination)
    {
        if (selected)
            NavigateCommand.Execute(destination);
    }

    [RelayCommand]
    private void Navigate(NavigationDestination destination)
    {
        if (!Enum.IsDefined(destination) || !SetProperty(ref _currentDestination, destination, nameof(CurrentDestination)))
            return;

        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(IsPortfolioSelected));
        OnPropertyChanged(nameof(IsSimulatorsSelected));
        OnPropertyChanged(nameof(IsGoalsSelected));
        OnPropertyChanged(nameof(IsHistorySelected));
        OnPropertyChanged(nameof(IsSettingsSelected));
    }

    [RelayCommand]
    private void ToggleMenu()
    {
        var expanded = !IsSidebarExpanded;
        ChangePreferences(settings => settings with { IsSidebarExpanded = expanded });
    }

    internal void SelectTheme(DesktopTheme theme)
    {
        if (Enum.IsDefined(theme) && Theme != theme)
            ChangePreferences(settings => settings with { Theme = theme });
    }

    internal void SelectLanguage(string? language)
    {
        if (language != Language && language is LocalSettings.EnglishLanguage or LocalSettings.BrazilianPortugueseLanguage)
            ChangePreferences(settings => settings with { Language = language });
    }

    internal void SetAutoRefreshEnabled(bool enabled)
    {
        if (enabled != Preferences.AutoRefreshEnabled)
            ChangePreferences(settings => settings with { AutoRefreshEnabled = enabled });
    }

    internal void SelectAutoRefreshInterval(int minutes)
    {
        if (minutes != Preferences.AutoRefreshMinutes && LocalSettings.RefreshIntervals.Contains(minutes))
            ChangePreferences(settings => settings with { AutoRefreshMinutes = minutes });
    }

    private void ChangePreferences(Func<LocalSettings, LocalSettings> update)
    {
        var previous = _preferences;
        try
        {
            _preferences = _store.Update(update);
            _noticeKey = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _diagnostics?.TryWrite(DiagnosticEvent.SettingsWrite, error, reason: (int)OperationFailure.FromException(error).Kind);
            _preferences = update(_preferences);
            _noticeKey = "SettingsNotSaved";
        }

        _localization.SetLanguage(Language);

        if (Theme != previous.Theme)
        {
            OnPropertyChanged(nameof(Theme));
            OnPropertyChanged(nameof(IsDarkTheme));
            OnPropertyChanged(nameof(IsLightTheme));
        }
        if (Language != previous.Language)
        {
            OnPropertyChanged(nameof(Language));
            OnPropertyChanged(nameof(IsEnglish));
            OnPropertyChanged(nameof(IsPortuguese));
        }
        if (IsSidebarExpanded != previous.IsSidebarExpanded)
            OnPropertyChanged(nameof(IsSidebarExpanded));

        if (Preferences.AutoRefreshEnabled != previous.AutoRefreshEnabled ||
            Preferences.AutoRefreshMinutes != previous.AutoRefreshMinutes)
            Portfolio.UsePreferences(Preferences);

        OnPropertyChanged(nameof(SidebarToggleText));
        OnPropertyChanged(nameof(PreferenceNotice));
        OnPropertyChanged(nameof(StatusText));
        Settings.RefreshBindings();
    }
}
