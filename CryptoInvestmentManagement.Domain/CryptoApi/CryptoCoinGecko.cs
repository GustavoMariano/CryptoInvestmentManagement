using System.Text.Json.Serialization;

namespace CryptoInvestmentManagement.Domain.CryptoApi;

public class CryptoCoinGecko
{
    [JsonPropertyName("symbol")]
    public string Symbol { get; set; }
    [JsonPropertyName("price")]
    public string Price { get; set; }
}
