using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Mobile.Resources.Localization;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal sealed class MobilePreferences : ObservableObject
{
    public LocalSettings Settings { get; private set; } = new();
    public bool IsReady { get; private set; }
    public CultureInfo Culture => MobileText.Culture(Settings.Language);
    public string Text(string key) => MobileText.Get(key, Culture);

    public void Initialize(LocalSettings settings)
    {
        if (IsReady)
            return;

        IsReady = true;
        Apply(settings);
    }

    public void Apply(LocalSettings settings)
    {
        Settings = settings;
        OnPropertyChanged(nameof(Settings));
    }
}
