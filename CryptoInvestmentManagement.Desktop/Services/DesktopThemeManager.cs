using System.Windows;
using CryptoInvestmentManagement.Infra.Settings;

namespace CryptoInvestmentManagement.Desktop.Services;

public static class DesktopThemeManager
{
    private const string FluentPrefix = "pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.";
    private const string PalettePart = "/CryptoInvestmentManagement.Desktop;component/Themes/";

    public static void Apply(Application application, DesktopTheme theme)
    {
        ArgumentNullException.ThrowIfNull(application);
        application.Dispatcher.VerifyAccess();

        var name = theme == DesktopTheme.Light ? "Light" : "Dark";
        var fluent = new Uri($"{FluentPrefix}{name}.xaml", UriKind.Absolute);
        var palette = new Uri($"pack://application:,,,{PalettePart}{name}.xaml", UriKind.Absolute);
        var dictionaries = application.Resources.MergedDictionaries;
        var paletteIndex = -1;
        var fluentIndex = -1;
        for (var index = 0; index < dictionaries.Count; index++)
        {
            var source = dictionaries[index].Source?.OriginalString;
            if (source is null)
                continue;
            if (source.Contains("PresentationFramework.Fluent;component/Themes/Fluent.", StringComparison.Ordinal))
                fluentIndex = index;
            else if (source.EndsWith("Themes/Dark.xaml", StringComparison.Ordinal) ||
                     source.EndsWith("Themes/Light.xaml", StringComparison.Ordinal))
                paletteIndex = index;
        }

        if (fluentIndex >= 0 && paletteIndex >= 0 &&
            dictionaries[fluentIndex].Source.OriginalString.EndsWith($"Fluent.{name}.xaml", StringComparison.Ordinal) &&
            dictionaries[paletteIndex].Source.OriginalString.EndsWith($"Themes/{name}.xaml", StringComparison.Ordinal))
            return;

        // Load both resources before changing the active dictionaries.
        var nativeResources = new ResourceDictionary { Source = fluent };
        var applicationColors = new ResourceDictionary { Source = palette };
        if (paletteIndex >= 0)
            dictionaries[paletteIndex] = applicationColors;
        if (fluentIndex >= 0)
            dictionaries[fluentIndex] = nativeResources;
        else
            dictionaries.Insert(0, nativeResources);
        if (paletteIndex < 0)
            dictionaries.Insert(fluentIndex < 0 ? 1 : fluentIndex + 1, applicationColors);
    }
}
