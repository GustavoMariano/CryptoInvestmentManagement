using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace CryptoInvestmentManagement.Services.ApiServices;

public class CoinGeckoApiService
{
    public const int MaxSymbolsPerRequest = 50;
    private const int PageSize = 250;
    private static readonly HttpClient Client = CreateClient();

    public async Task<decimal?> GetTetherUsdPriceAsync(CancellationToken cancellationToken)
    {
        var prices = await Client.GetFromJsonAsync<Dictionary<string, Dictionary<string, decimal?>?>>(
            "/api/v3/simple/price?ids=tether&vs_currencies=usd&precision=full", cancellationToken);

        return prices is not null && prices.TryGetValue("tether", out var quote) && quote is not null &&
            quote.TryGetValue("usd", out var price) && price is > 0m
            ? price
            : null;
    }

    public async Task<Dictionary<string, decimal>> GetUsdPricesBySymbolAsync(
        IReadOnlyCollection<string> symbols, CancellationToken cancellationToken)
    {
        var prices = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var lookup = string.Join(",", symbols.Select(symbol => Uri.EscapeDataString(symbol.ToLowerInvariant())));
        var quotes = await Client.GetFromJsonAsync<List<MarketQuote?>>(
            $"/api/v3/coins/markets?vs_currency=usd&symbols={lookup}&include_tokens=all&per_page={PageSize}&precision=full",
            cancellationToken);

        // A full page may be truncated. Do not treat a single returned match as unambiguous in that case.
        if (quotes is null || quotes.Count >= PageSize)
            return prices;

        foreach (var matches in quotes.OfType<MarketQuote>()
                     .GroupBy(quote => quote.Symbol, StringComparer.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(matches.Key) && matches.Count() == 1 && matches.First().Price is > 0m and decimal price)
                prices.Add(matches.Key, price);
        }

        return prices;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            BaseAddress = new Uri("https://api.coingecko.com"),
            Timeout = TimeSpan.FromSeconds(5)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CryptoInvestmentManagement/1.0");
        return client;
    }

    private sealed record MarketQuote(
        [property: JsonPropertyName("symbol")] string? Symbol,
        [property: JsonPropertyName("current_price")] decimal? Price);
}
