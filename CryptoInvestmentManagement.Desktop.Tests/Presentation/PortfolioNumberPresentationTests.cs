using System.Globalization;
using CryptoInvestmentManagement.Desktop.Converters;
using Xunit;

namespace CryptoInvestmentManagement.Desktop.Tests.Presentation;

public sealed class PortfolioNumberPresentationTests
{
    [Theory]
    [InlineData("en-US", "$12,850.75")]
    [InlineData("pt-BR", "US$ 12.850,75")]
    public void DisplaysUsdWithTheSelectedLanguageWithoutChangingCurrency(string culture, string expected)
    {
        var formatted = PortfolioNumberConverter.Format(12850.75m, PortfolioNumberKind.Usd,
            CultureInfo.GetCultureInfo(culture));
        Assert.Equal(expected, formatted);
    }

    [Fact]
    public void KeepsTinyPositiveQuantityAndPriceDistinctFromZero()
    {
        var culture = CultureInfo.GetCultureInfo("en-US");
        const decimal amount = 0.0000000000000000000000000001m;
        Assert.Equal("0.0000000000000000000000000001",
            PortfolioNumberConverter.Format(amount, PortfolioNumberKind.Quantity, culture));
        Assert.Equal("$0.0000000000000000000000000001",
            PortfolioNumberConverter.Format(amount, PortfolioNumberKind.UnitUsd, culture));
        Assert.Equal("—", PortfolioNumberConverter.Format(null, PortfolioNumberKind.UnitUsd, culture));
    }

    [Fact]
    public void TooltipCanShowAllPersistedDigitsWhileCompactValueUsesDisplayPrecision()
    {
        var culture = CultureInfo.GetCultureInfo("en-US");
        const decimal amount = 9123.456789123456789123456789m;
        Assert.Equal("$9,123.46", PortfolioNumberConverter.Format(amount, PortfolioNumberKind.Usd, culture));
        Assert.Equal("$9,123.456789123456789123456789",
            PortfolioNumberConverter.Format(amount, PortfolioNumberKind.Usd, culture, fullPrecision: true));
    }

    [Fact]
    public void ExpectsPercentagePointsFromTheCore()
    {
        Assert.Equal("-12,75%", PortfolioNumberConverter.Format(-12.75m, PortfolioNumberKind.Percent,
            CultureInfo.GetCultureInfo("pt-BR")));
    }
}
