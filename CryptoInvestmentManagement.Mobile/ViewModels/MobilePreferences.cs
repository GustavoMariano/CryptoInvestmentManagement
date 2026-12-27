using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Mobile.Resources.Localization;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal sealed class MobilePreferences : ObservableObject, IImportTexts
{
    public LocalSettings Settings { get; private set; } = new();
    public bool IsReady { get; private set; }
    public CultureInfo Culture => MobileText.Culture(Settings.Language);
    public string Text(string key) => MobileText.Get(key, Culture);
    public string this[string key] => Text(key);
    public string Describe(CryptoInvestmentManagement.Services.Diagnostics.OperationError error) => Text(error switch
    {
        CryptoInvestmentManagement.Services.Diagnostics.OperationError.AccessDenied => "ImportAccessDenied",
        CryptoInvestmentManagement.Services.Diagnostics.OperationError.Cancelled => "ImportResultCancelled",
        _ => "ImportLocalError"
    });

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
