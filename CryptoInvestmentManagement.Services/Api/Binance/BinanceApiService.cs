using CryptoInvestmentManagement.Domain.CryptoBinanceApi;
using System.Text.Json;

namespace CryptoInvestmentManagement.Services.Api.Binance;

public class BinanceApiService
{
    private readonly HttpClient _httpClient;

    public BinanceApiService()
    {
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri("https://api.binance.com")
        };
    }

    public async Task<List<CryptoBinance>> GetCryptoPricesAsync()
    {
        var response = await _httpClient.GetAsync("/api/v3/ticker/price");

        if (!response.IsSuccessStatusCode)
        {
            throw new Exception($"Error calling the API: {response.StatusCode}");
        }

        var json = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<List<CryptoBinance>>(json);
    }
}
