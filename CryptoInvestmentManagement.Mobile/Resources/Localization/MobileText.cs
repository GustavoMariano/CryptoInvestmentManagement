using System.Globalization;
using System.Resources;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Settings;

namespace CryptoInvestmentManagement.Mobile.Resources.Localization;

internal static class MobileText
{
    private static readonly ResourceManager Catalog = new(
        "CryptoInvestmentManagement.Mobile.Resources.Localization.Strings", typeof(MobileText).Assembly);

    public static CultureInfo Culture(string language) => CultureInfo.GetCultureInfo(
        language == LocalSettings.BrazilianPortugueseLanguage ? language : LocalSettings.EnglishLanguage);

    public static string Get(string key, CultureInfo culture) =>
        Catalog.GetString(key, culture) ?? throw new InvalidOperationException($"Missing mobile resource: {key}");

    public static string FormatUsd(decimal amount, CultureInfo culture) => $"USD {DecimalInput.Format(amount, culture)}";
}
