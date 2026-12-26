using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Finance;

public class DecimalInputTests
{
    [Theory]
    [InlineData("0.0123", "0.0123")]
    [InlineData("0,0123", "0.0123")]
    [InlineData("150.50", "150.5")]
    [InlineData("150,50", "150.5")]
    [InlineData("1234.5678", "1234.5678")]
    [InlineData("1234,5678", "1234.5678")]
    [InlineData("1.234,56", "1234.56")]
    [InlineData("1,234.56", "1234.56")]
    [InlineData("0.00000001", "0.00000001")]
    [InlineData("0,00000001", "0.00000001")]
    [InlineData(".5", "0.5")]
    [InlineData(",5", "0.5")]
    [InlineData("-12.35", "-12.35")]
    [InlineData("-12,35", "-12.35")]
    [InlineData("1000", "1000")]
    [InlineData("1.234", "1.234")]
    [InlineData("1,234", "1.234")]
    [InlineData("1,234,567", "1234567")]
    [InlineData("1.234.567", "1234567")]
    [InlineData("  +12.345.678,9010  ", "12345678.901")]
    [InlineData("-12,345,678.9010", "-12345678.901")]
    [InlineData("0", "0")]
    [InlineData("-0,000", "0")]
    [InlineData("0,1234567890123456789012345678", "0.1234567890123456789012345678")]
    [InlineData("0.0000000000000000000000000001", "0.0000000000000000000000000001")]
    [InlineData("79.228.162.514.264.337.593.543.950.335,00", "79228162514264337593543950335")]
    [InlineData("-79,228,162,514,264,337,593,543,950,335.00", "-79228162514264337593543950335")]
    public void ManualEntryPreservesExactValueAcrossAppAndSystemCultures(string input, string invariant)
    {
        var expected = decimal.Parse(invariant, CultureInfo.InvariantCulture);
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            foreach (var locale in new[] { "en-US", "pt-BR" })
            {
                var appCulture = CultureInfo.GetCultureInfo(locale);
                var systemCulture = CultureInfo.GetCultureInfo(locale == "pt-BR" ? "en-US" : "pt-BR");
                CultureInfo.CurrentCulture = systemCulture;
                Assert.True(DecimalInput.TryParseUser(input, out var value));
                Assert.Equal(expected, value);
                var normalized = DecimalInput.NormalizeUser(input, appCulture);
                Assert.Equal(invariant.Replace(".", appCulture.NumberFormat.NumberDecimalSeparator), normalized);
                Assert.Equal(normalized, DecimalInput.NormalizeUser(normalized, appCulture));
                var switched = DecimalInput.NormalizeUser(normalized, systemCulture);
                Assert.True(DecimalInput.TryParseUser(switched, out var restored));
                Assert.Equal(expected, restored);
            }
        }
        finally { CultureInfo.CurrentCulture = originalCulture; }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("-")]
    [InlineData(".")]
    [InlineData("1,")]
    [InlineData("1.234,")]
    [InlineData("1,23,456")]
    [InlineData("1234.567.890")]
    [InlineData("1.234.56")]
    [InlineData("1,23.45")]
    [InlineData("1.234,567.89")]
    [InlineData("1..234")]
    [InlineData("1,,234.56")]
    [InlineData("1 234,56")]
    [InlineData("USD 12,50")]
    [InlineData("12,5%")]
    [InlineData("1e-8")]
    [InlineData("12-")]
    [InlineData("79228162514264337593543950336")]
    [InlineData("79228162514264337593543950335,1")]
    [InlineData("0,00000000000000000000000000001")]
    [InlineData("1.00000000000000000000000000001")]
    public void ManualEntryRejectsIncompleteMalformedAndUnrepresentableValues(string? input)
    {
        Assert.False(DecimalInput.TryParseUser(input, out _));
        if (input is not null)
        {
            Assert.Equal(input, DecimalInput.NormalizeUser(input, CultureInfo.GetCultureInfo("pt-BR")));
            Assert.Equal(input, DecimalInput.NormalizeUser(input, CultureInfo.GetCultureInfo("en-US")));
        }
    }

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
