using System.Text.Json.Serialization;

namespace CryptoInvestmentManagement.Domain.CryptoBinanceApi;

public class CryptoBinance
{
    [JsonPropertyName("symbol")]
    public string? Symbol { get; set; }

    [JsonPropertyName("price")]
    public string? Price { get; set; }
}
