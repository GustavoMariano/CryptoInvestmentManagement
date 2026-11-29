using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Infra.Settings;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed partial class SettingsViewModel(MainViewModel shell) : ObservableObject
{
    public bool IsDarkTheme
    {
        get => shell.IsDarkTheme;
        set
        {
            if (value)
                SelectThemeCommand.Execute(DesktopTheme.Dark);
        }
    }

    public bool IsLightTheme
    {
        get => shell.IsLightTheme;
        set
        {
            if (value)
                SelectThemeCommand.Execute(DesktopTheme.Light);
        }
    }

    public bool IsEnglish
    {
        get => shell.IsEnglish;
        set
        {
            if (value)
                SelectLanguageCommand.Execute(LocalSettings.EnglishLanguage);
        }
    }

    public bool IsPortuguese
    {
        get => shell.IsPortuguese;
        set
        {
            if (value)
                SelectLanguageCommand.Execute(LocalSettings.BrazilianPortugueseLanguage);
        }
    }

    public bool IsSidebarExpanded
    {
        get => shell.IsSidebarExpanded;
        set
        {
            if (value != shell.IsSidebarExpanded)
                ToggleMenuCommand.Execute(null);
        }
    }
    public string SidebarToggleText => shell.SidebarToggleText;
    public string? PreferenceNotice => shell.PreferenceNotice;

    [RelayCommand]
    private void SelectTheme(DesktopTheme theme) => shell.SelectTheme(theme);

    [RelayCommand]
    private void SelectLanguage(string? language) => shell.SelectLanguage(language);

    public IRelayCommand ToggleMenuCommand => shell.ToggleMenuCommand;

    internal void RefreshBindings() => OnPropertyChanged(string.Empty);
}
