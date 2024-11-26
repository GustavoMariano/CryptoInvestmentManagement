using System.Text.Json;

namespace CryptoInvestmentManagement.Services.ApiServices;

public class CoinGeckoApiService
{
    private readonly HttpClient _httpClient;

    public CoinGeckoApiService()
    {
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri("https://api.coingecko.com")
        };
    }

    public async Task<decimal> GetCryptoPriceAsync(string coinSymbol)
    {
        var response = await _httpClient.GetAsync($"/api/v3/simple/price?ids={coinSymbol}&vs_currencies=usd");

        if (!response.IsSuccessStatusCode)
            throw new Exception($"Error calling the API: {response.StatusCode}");

        var json = await response.Content.ReadAsStringAsync();

        var data = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, decimal>>>(json);

        if (data != null && data.Keys.Contains(coinSymbol, StringComparer.OrdinalIgnoreCase))
        {
            var usdData = data.FirstOrDefault(x => x.Key.Equals(coinSymbol, StringComparison.OrdinalIgnoreCase)).Value;
            if (usdData != null && usdData.TryGetValue("usd", out var price))
                return price;
        }

        throw new Exception($"Price for {coinSymbol} not found.");
    }
}
