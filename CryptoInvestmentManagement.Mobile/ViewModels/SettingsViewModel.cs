using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Mobile.Services;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal sealed class SettingsViewModel : ObservableObject
{
    private static readonly Uri DeveloperProfile = new("https://www.linkedin.com/in/gustavo-mariano/");
    private readonly MobilePreferences _preferences;
    private readonly MobileServices _services;
    private string? _errorKey;

    public SettingsViewModel(MobilePreferences preferences, MobileServices services, DataManagementViewModel data)
    {
        _preferences = preferences;
        _services = services;
        Data = data;
        ChangeCommand = new AsyncRelayCommand<string>(ChangeAsync, _ => _preferences.IsReady && !Data.IsBusy);
        OpenProfileCommand = new AsyncRelayCommand(OpenProfileAsync);
        ChangeCommand.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CanChangeHistory));
        data.PropertyChanged += (_, _) =>
        {
            ChangeCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanChangeHistory));
        };
        preferences.PropertyChanged += (_, _) =>
        {
            ChangeCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(string.Empty);
        };
    }

    public IAsyncRelayCommand<string> ChangeCommand { get; }
    public DataManagementViewModel Data { get; }
    public IAsyncRelayCommand OpenProfileCommand { get; }
    public string Title => Text("Settings");
    public string Intro => Text("SettingsIntro");
    public string Appearance => Text("Appearance");
    public string Theme => Text("Theme");
    public string ThemeDark => Text("ThemeDark");
    public string ThemeLight => Text("ThemeLight");
    public string Language => Text("Language");
    public string LanguageEnglish => Text("LanguageEnglish");
    public string LanguagePortuguese => Text("LanguagePortuguese");
    public string About => Text("About");
    public string Product => Text("Product");
    public string Version => string.Format(_preferences.Culture, Text("Version"), AppInfo.Current.VersionString);
    public string Description => Text("AboutDescription");
    public string Credits => Text("Credits");
    public string LinkedIn => Text("LinkedIn");
    public string QuoteSource => Text("QuoteSource");
    public string LicensesHeading => Text("LicensesHeading");
    public string Licenses => Text("Licenses");
    public string HistoryHeading => Text("History");
    public string HistoryRecord => Text("HistoryRecord");
    public string HistoryExplanation => Text("HistoryRecordExplanation");
    public bool RecordsHistory => _preferences.Settings.PortfolioHistoryEnabled;
    public bool CanChangeHistory => _preferences.IsReady && !ChangeCommand.IsRunning && !Data.IsBusy;
    public string RefreshHeading => Text("DataQuotes");
    public string RefreshNote => Text("DataQuotesNote");
    public IReadOnlyList<string> RefreshChoices => new[] { Text("DataRefreshOff") }
        .Concat(LocalSettings.RefreshIntervals.Select(minutes => string.Format(_preferences.Culture, Text("DataRefreshMinutes"), minutes)))
        .ToArray();
    public int RefreshSelection
    {
        get
        {
            var current = _preferences.Settings;
            return current.AutoRefreshEnabled ? Array.IndexOf(LocalSettings.RefreshIntervals.ToArray(), current.AutoRefreshMinutes) + 1 : 0;
        }
    }
    public bool IsDark => _preferences.Settings.Theme == DesktopTheme.Dark;
    public bool IsLight => !IsDark;
    public bool IsPortuguese => _preferences.Settings.Language == LocalSettings.BrazilianPortugueseLanguage;
    public bool IsEnglish => !IsPortuguese;
    public bool HasError => _errorKey is not null;
    public string Error => _errorKey is { } key ? Text(key) : "";

    private string Text(string key) => _preferences.Text(key);

    private async Task ChangeAsync(string? value)
    {
        SetError(null);
        try
        {
            var changed = await Task.Run(() => _services.UpdatePreferencesAsync(current => value switch
            {
                "dark" => current with { Theme = DesktopTheme.Dark },
                "light" => current with { Theme = DesktopTheme.Light },
                "history-on" => current with { PortfolioHistoryEnabled = true },
                "history-off" => current with { PortfolioHistoryEnabled = false },
                "refresh-off" => current with { AutoRefreshEnabled = false },
                "refresh-5" => current with { AutoRefreshEnabled = true, AutoRefreshMinutes = 5 },
                "refresh-15" => current with { AutoRefreshEnabled = true, AutoRefreshMinutes = 15 },
                "refresh-30" => current with { AutoRefreshEnabled = true, AutoRefreshMinutes = 30 },
                LocalSettings.EnglishLanguage or LocalSettings.BrazilianPortugueseLanguage => current with { Language = value },
                _ => throw new ArgumentOutOfRangeException(nameof(value))
            }));
            _preferences.Apply(changed);
            if (value == "history-on")
                await Task.Run(_services.ReloadLocalAsync);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            await Task.Run(() => _services.Diagnostics.TryWrite(DiagnosticEvent.SettingsWrite, error));
            SetError("SaveError");
            OnPropertyChanged(nameof(RecordsHistory));
            OnPropertyChanged(nameof(RefreshSelection));
        }
    }

    private async Task OpenProfileAsync()
    {
        SetError(null);
        try
        {
            if (!await Browser.Default.OpenAsync(DeveloperProfile, BrowserLaunchMode.External))
                SetError("BrowserError");
        }
        catch (Exception)
        {
            SetError("BrowserError");
        }
    }

    private void SetError(string? key)
    {
        _errorKey = key;
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
    }
}
