using System.Text.Json;
using CryptoInvestmentManagement.Domain.CryptoBinanceApi;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Domain;

public class CryptoBinanceTests
{
    [Fact]
    public void Deserialize_WithValidFields_PreservesPairAndPriceText()
    {
        var quote = JsonSerializer.Deserialize<CryptoBinance>("""{"symbol":"BTCUSDT","price":"100000.25"}""");

        Assert.NotNull(quote);
        Assert.Equal("BTCUSDT", quote.Symbol);
        Assert.Equal("100000.25", quote.Price);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"symbol":null,"price":null}""")]
    public void Deserialize_WithMissingOrNullFields_LeavesBothUnavailable(string json)
    {
        var quote = JsonSerializer.Deserialize<CryptoBinance>(json);

        Assert.NotNull(quote);
        Assert.Null(quote.Symbol);
        Assert.Null(quote.Price);
    }

    [Theory]
    [InlineData("""{"symbol":"BTCUSDT"}""", "BTCUSDT", null)]
    [InlineData("""{"price":"0.00000015","symbol":null}""", null, "0.00000015")]
    public void Deserialize_WithOneAvailableField_DoesNotInventTheOther(string json, string? symbol, string? price)
    {
        var quote = JsonSerializer.Deserialize<CryptoBinance>(json);

        Assert.NotNull(quote);
        Assert.Equal(symbol, quote.Symbol);
        Assert.Equal(price, quote.Price);
    }
}
