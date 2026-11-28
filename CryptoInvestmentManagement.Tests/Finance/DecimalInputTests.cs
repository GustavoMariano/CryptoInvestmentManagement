using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Finance;

public class DecimalInputTests
{
    [Theory]
    [InlineData("pt-BR", "0,05")]
    [InlineData("en-US", "0.05")]
    [InlineData("pt-BR", " +00,0500 ")]
    [InlineData("en-US", ".05")]
    public void TryParse_WithMatchingDecimalSeparator_PreservesValue(string locale, string input)
    {
        Assert.True(DecimalInput.TryParse(input, CultureInfo.GetCultureInfo(locale), out var value));
        Assert.Equal(0.05m, value);
    }

    [Theory]
    [InlineData("pt-BR", "1.234")]
    [InlineData("en-US", "1,234")]
    [InlineData("pt-BR", "1.234,56")]
    [InlineData("en-US", "1,234.56")]
    [InlineData("en-US", "1.2.3")]
    [InlineData("pt-BR", "abc")]
    [InlineData("pt-BR", "   ")]
    [InlineData("pt-BR", "")]
    [InlineData("en-US", null)]
    [InlineData("en-US", "1e-8")]
    [InlineData("en-US", "79228162514264337593543950336")]
    [InlineData("en-US", "79228162514264337593543950335.1")]
    [InlineData("en-US", "0.00000000000000000000000000001")]
    [InlineData("en-US", "1.00000000000000000000000000001")]
    public void TryParse_WithAmbiguousOrUnrepresentableInput_RejectsIt(string locale, string? input)
    {
        Assert.False(DecimalInput.TryParse(input, CultureInfo.GetCultureInfo(locale), out var value));
        Assert.Equal(0m, value);
    }

    [Fact]
    public void TryParse_UsingProviderCulture_PreservesSmallUnitPriceAndRejectsGrouping()
    {
        Assert.True(DecimalInput.TryParse("0.00000015", CultureInfo.InvariantCulture, out var price));
        Assert.Equal(0.00000015m, price);
        Assert.False(DecimalInput.TryParse("0,00000015", CultureInfo.InvariantCulture, out _));
    }

    [Theory]
    [InlineData("pt-BR", "-0,0000000000000000000000000001")]
    [InlineData("en-US", "-0.0000000000000000000000000001")]
    public void Format_ThenParse_RoundTripsSmallSignedLegacyValue(string locale, string expectedText)
    {
        const decimal target = -0.0000000000000000000000000001m;
        var culture = CultureInfo.GetCultureInfo(locale);

        var text = DecimalInput.Format(target, culture);

        Assert.Equal(expectedText, text);
        Assert.True(DecimalInput.TryParse(text, culture, out var value));
        Assert.Equal(target, value);
    }

    [Fact]
    public void TryParse_AtMaximumDecimal_AcceptsExactValue()
    {
        Assert.True(DecimalInput.TryParse("79228162514264337593543950335", CultureInfo.InvariantCulture, out var value));
        Assert.Equal(decimal.MaxValue, value);
    }
}
