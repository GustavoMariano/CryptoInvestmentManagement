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

        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("CryptoInvestmentManagement/1.0");

        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public async Task<decimal> GetCryptoPriceAsync(string coinId)
    {
        var response = await _httpClient.GetAsync($"/api/v3/simple/price?ids={coinId.ToLower()}&vs_currencies=usd");

        if (!response.IsSuccessStatusCode)
            throw new Exception($"Error calling the API: {response.StatusCode}");

        var json = await response.Content.ReadAsStringAsync();
        var data = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, decimal>>>(json);

        if (data != null && data.TryGetValue(coinId.ToLower(), out var usdData) && usdData.TryGetValue("usd", out var price))
            return price;

        throw new Exception($"Price for {coinId} not found.");
    }

}
