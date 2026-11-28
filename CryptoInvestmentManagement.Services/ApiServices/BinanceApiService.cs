using System.Globalization;
using System.Net.Http.Json;
using CryptoInvestmentManagement.Domain.CryptoBinanceApi;
using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Services.ApiServices;

public class BinanceApiService
{
    private static readonly HttpClient Client = new()
    {
        BaseAddress = new Uri("https://api.binance.com"),
        Timeout = TimeSpan.FromSeconds(5)
    };

    public async Task<Dictionary<string, decimal>> GetPairPricesAsync(CancellationToken cancellationToken)
    {
        var quotes = await Client.GetFromJsonAsync<List<CryptoBinance?>>("/api/v3/ticker/price", cancellationToken);
        var prices = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

        foreach (var quote in quotes ?? [])
        {
            if (quote?.Symbol is { Length: > 0 } symbol &&
                DecimalInput.TryParse(quote.Price, CultureInfo.InvariantCulture, out var price) &&
                price > 0m)
            {
                prices.TryAdd(symbol, price);
            }
        }

        return prices;
    }
}
