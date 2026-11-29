using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Infra.Settings;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _shell;

    public SettingsViewModel(MainViewModel shell) => _shell = shell;
    public bool IsDarkTheme
    {
        get => _shell.IsDarkTheme;
        set
        {
            if (value)
                SelectThemeCommand.Execute(DesktopTheme.Dark);
        }
    }

    public bool IsLightTheme
    {
        get => _shell.IsLightTheme;
        set
        {
            if (value)
                SelectThemeCommand.Execute(DesktopTheme.Light);
        }
    }

    public bool IsEnglish
    {
        get => _shell.IsEnglish;
        set
        {
            if (value)
                SelectLanguageCommand.Execute(LocalSettings.EnglishLanguage);
        }
    }

    public bool IsPortuguese
    {
        get => _shell.IsPortuguese;
        set
        {
            if (value)
                SelectLanguageCommand.Execute(LocalSettings.BrazilianPortugueseLanguage);
        }
    }

    public bool IsSidebarExpanded
    {
        get => _shell.IsSidebarExpanded;
        set
        {
            if (value != _shell.IsSidebarExpanded)
                ToggleMenuCommand.Execute(null);
        }
    }
    public string SidebarToggleText => _shell.SidebarToggleText;
    public string? PreferenceNotice => _shell.PreferenceNotice;

    public bool IsAutoRefreshEnabled
    {
        get => _shell.Preferences.AutoRefreshEnabled;
        set => _shell.SetAutoRefreshEnabled(value);
    }

    public IReadOnlyList<int> AutoRefreshIntervals => LocalSettings.RefreshIntervals;

    public int AutoRefreshMinutes
    {
        get => _shell.Preferences.AutoRefreshMinutes;
        set => _shell.SelectAutoRefreshInterval(value);
    }

    [RelayCommand]
    private void SelectTheme(DesktopTheme theme) => _shell.SelectTheme(theme);

    [RelayCommand]
    private void SelectLanguage(string? language) => _shell.SelectLanguage(language);

    public IRelayCommand ToggleMenuCommand => _shell.ToggleMenuCommand;

    internal void RefreshBindings()
    {
        UpdateStorageMessage();
        OnPropertyChanged(string.Empty);
    }
}
