using System.Collections;
using System.Globalization;
using System.Resources;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.Diagnostics;
using Xunit;

namespace CryptoInvestmentManagement.Desktop.Tests;

public sealed class LocalizationTests
{
    [Fact]
    public void EnglishAndBrazilianPortugueseHaveIdenticalNonemptyResourceKeys()
    {
        var resources = new ResourceManager("CryptoInvestmentManagement.Desktop.Localization.Resources",
            typeof(LocalizationSource).Assembly);
        var english = ReadResources(CultureInfo.InvariantCulture);
        var portuguese = ReadResources(CultureInfo.GetCultureInfo(LocalSettings.BrazilianPortugueseLanguage));

        Assert.NotEmpty(english);
        Assert.Equal(english.Keys.OrderBy(key => key, StringComparer.Ordinal),
            portuguese.Keys.OrderBy(key => key, StringComparer.Ordinal));
        Assert.All(english.Values.Concat(portuguese.Values), value => Assert.False(string.IsNullOrWhiteSpace(value)));

        Dictionary<string, string> ReadResources(CultureInfo language) =>
            resources.GetResourceSet(language, createIfNotExists: true, tryParents: false)!
                .Cast<DictionaryEntry>().ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!, StringComparer.Ordinal);
    }

    [Fact]
    public void LanguageChangesNotifyBindingsAndUseUsdWithLocalNumberSeparators()
    {
        var localization = new LocalizationSource();
        var changed = new List<string?>();
        localization.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.Equal("$12,850.75", localization.FormatUsd(12850.75m));
        Assert.Equal("Portfolio", localization["Portfolio"]);
        Assert.True(localization.TryParseDecimal("12850.75", out var english));
        localization.SetLanguage(LocalSettings.BrazilianPortugueseLanguage);

        Assert.Equal("US$ 12.850,75", localization.FormatUsd(12850.75m));
        Assert.Equal("Carteira", localization["Portfolio"]);
        Assert.Equal("Indisponível", localization.FormatUsd(null));
        Assert.True(localization.TryParseDecimal("12850,75", out var portuguese));
        Assert.True(localization.TryParseDecimal("12850.75", out var alternate));
        Assert.Equal(portuguese, alternate);
        Assert.Equal(english, portuguese);
        Assert.Equal(new[] { nameof(LocalizationSource.Culture), "Item[]" }, changed);

        foreach (var error in Enum.GetValues<OperationError>())
            Assert.DoesNotContain("[", localization.Describe(error), StringComparison.Ordinal);
    }
}
