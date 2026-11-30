using System.ComponentModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed partial class SettingsViewModel
{
    private static readonly Assembly DesktopAssembly = typeof(SettingsViewModel).Assembly;
    private static readonly Uri DeveloperProfile = new(DesktopAssembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "DeveloperUrl").Value!, UriKind.Absolute);

    [ObservableProperty] private bool _hasDeveloperProfileError;

    public string DeveloperName => DesktopAssembly.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company;
    public string Version => DesktopAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
        ?.InformationalVersion.Split('+')[0] ?? DesktopAssembly.GetName().Version?.ToString() ?? "—";

    [RelayCommand]
    private void OpenDeveloperProfile()
    {
        HasDeveloperProfileError = false;
        try
        {
            _shell.Dialogs.OpenExternalLink(DeveloperProfile);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            HasDeveloperProfileError = true;
        }
    }
}
