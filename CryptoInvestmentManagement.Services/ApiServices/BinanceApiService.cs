using System.Globalization;
using System.Text.Json;
using CryptoInvestmentManagement.Domain.CryptoBinanceApi;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Services.MarketData;

namespace CryptoInvestmentManagement.Services.ApiServices;

internal sealed class BinanceApiService(MarketHttpClient http, TimeProvider clock, TimeSpan catalogLifetime)
{
    private const string BaseUrl = "https://data-api.binance.vision/api/v3/";
    private const string CatalogUrl = BaseUrl + "exchangeInfo?symbolStatus=TRADING&permissions=SPOT&showPermissionSets=false";
    private const string PricesUrl = BaseUrl + "ticker/price?symbolStatus=TRADING";
    private Catalog? _catalog;

    internal async Task<BinanceQuotes> GetAsync(IReadOnlySet<string> symbols, CancellationToken cancellation)
    {
        var output = new BinanceQuotes();
        var now = clock.GetUtcNow();
        if (_catalog is not { } catalog || now < catalog.ObservedUtc || now - catalog.ObservedUtc >= catalogLifetime)
        {
            var response = await http.GetAsync(CatalogUrl, cancellation).ConfigureAwait(false);
            using var document = response.Document;
            if (document is null || ReadCatalog(document.RootElement, response.ReceivedUtc) is not { } incoming)
                return output with { Failure = response.Failure ?? new MarketFailure(MarketError.InvalidResponse) };
            _catalog = catalog = incoming;
        }

        var requested = symbols.Select(symbol => new AssetPairs(symbol, catalog.Find(symbol, "USD"), catalog.Find(symbol, "USDT"))).ToArray();
        var stablecoinInverse = catalog.Find("USD", "USDT");
        foreach (var asset in requested)
        {
            if (!asset.Usd.Exists && !asset.Usdt.Exists && !(asset.Symbol == "USDT" && stablecoinInverse.Exists))
                output.Errors.Add(asset.Symbol, MarketError.MissingPair);
        }
        if (output.Errors.Count == requested.Length)
            return output;

        var fetched = await http.GetAsync(PricesUrl, cancellation).ConfigureAwait(false);
        using var tickers = fetched.Document;
        if (tickers is null || tickers.RootElement.ValueKind != JsonValueKind.Array || tickers.RootElement.GetArrayLength() == 0)
            return output with { Failure = fetched.Failure ?? new MarketFailure(MarketError.InvalidResponse) };

        var relevant = requested.SelectMany(pair => new[] { pair.Usd.Code, pair.Usdt.Code })
            .Append(catalog.Find("USDT", "USD").Code).Append(stablecoinInverse.Code)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        var prices = ReadTickers(tickers.RootElement, relevant, out var hasTickerSymbol);
        if (!hasTickerSymbol)
            return output with { Failure = new MarketFailure(MarketError.InvalidResponse) };
        var anchor = GetUsdtUsd(catalog, prices);
        foreach (var asset in requested)
        {
            if (output.Errors.ContainsKey(asset.Symbol))
                continue;
            var usd = GetPrice(asset.Usd, prices);
            var usdt = GetPrice(asset.Usdt, prices);
            var selected = usd;
            string? conversionPair = null;
            decimal? rate = null;

            if (usd.Value is null && usd.Error != MarketError.Ambiguous)
            {
                if (asset.Symbol == "USDT" && anchor.Value is not null)
                {
                    selected = anchor;
                    conversionPair = anchor.Pair;
                    rate = anchor.Value;
                }
                else if (usdt.Value is decimal inUsdt)
                {
                    selected = UsdQuote.FromUsdt(inUsdt, anchor.Value) is decimal converted
                        ? new PriceResult(converted, usdt.Pair, null)
                        : new PriceResult(null, null, anchor.Error == MarketError.Ambiguous
                            ? MarketError.Ambiguous : MarketError.ConversionUnavailable);
                    conversionPair = anchor.Pair;
                    rate = anchor.Value;
                }
                else if (usd.Error == MarketError.NotFound)
                {
                    selected = usdt;
                }
            }

            if (selected.Value is decimal amount)
            {
                var quote = new MarketPrice(asset.Symbol, selected.Pair!, amount, fetched.StartedUtc, fetched.ReceivedUtc,
                    conversionPair, rate);
                if (quote.IsValid)
                {
                    output.Prices.Add(asset.Symbol, quote);
                    continue;
                }
            }
            output.Errors.Add(asset.Symbol, selected.Error ?? MarketError.InvalidResponse);
        }
        return output;
    }

    private static Catalog? ReadCatalog(JsonElement root, DateTimeOffset observedUtc)
    {
        var symbols = Field(root, "symbols");
        if (symbols.ValueKind != JsonValueKind.Array)
            return null;

        var markets = new HashSet<(string Code, string Asset, string Quote)>();
        foreach (var entry in symbols.EnumerateArray())
        {
            if (Text(entry, "status") == "TRADING" && Field(entry, "isSpotTradingAllowed").ValueKind == JsonValueKind.True &&
                MarketPrice.NormalizeSymbol(Text(entry, "symbol")) is { } code &&
                MarketPrice.NormalizeSymbol(Text(entry, "baseAsset")) is { } asset &&
                MarketPrice.NormalizeSymbol(Text(entry, "quoteAsset")) is { } quote && asset != quote)
                markets.Add((code, asset, quote));
        }
        if (markets.Count == 0)
            return null;

        var collisions = markets.GroupBy(market => market.Code).Where(group => group.Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var pairs = new Dictionary<(string, string), Pair>();
        foreach (var group in markets.Where(market => market.Quote is "USD" or "USDT")
                     .GroupBy(market => (market.Asset, market.Quote)))
        {
            var first = group.First();
            pairs.Add(group.Key, group.Count() > 1 || collisions.Contains(first.Code)
                ? new Pair(null, true) : new Pair(first.Code, false));
        }
        return new Catalog(pairs, observedUtc);
    }

    private static Dictionary<string, PriceResult> ReadTickers(JsonElement tickerRows, HashSet<string> relevant,
        out bool hasTickerSymbol)
    {
        var prices = new Dictionary<string, PriceResult>(StringComparer.Ordinal);
        hasTickerSymbol = false;
        foreach (var row in tickerRows.EnumerateArray())
        {
            if (MarketPrice.NormalizeSymbol(Text(row, "symbol")) is not { } symbol)
                continue;
            hasTickerSymbol = true;
            if (!relevant.Contains(symbol))
                continue;

            var price = ReadTickerPrice(row) is decimal parsed
                ? new PriceResult(parsed, symbol, null) : new PriceResult(null, null, MarketError.InvalidPrice);
            if (!prices.TryAdd(symbol, price))
                prices[symbol] = new PriceResult(null, null, MarketError.Ambiguous);
        }
        return prices;
    }

    private static decimal? ReadTickerPrice(JsonElement row)
    {
        if (Field(row, "price").ValueKind != JsonValueKind.String)
            return null;
        try
        {
            return DecimalInput.TryParse(row.Deserialize<CryptoBinance>()?.Price, CultureInfo.InvariantCulture, out var price) &&
                price > 0m ? price : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PriceResult GetUsdtUsd(Catalog catalog, Dictionary<string, PriceResult> prices)
    {
        var direct = GetPrice(catalog.Find("USDT", "USD"), prices);
        if (direct.Value is not null || direct.Error == MarketError.Ambiguous)
            return direct;

        var inverse = GetPrice(catalog.Find("USD", "USDT"), prices);
        if (inverse.Error == MarketError.Ambiguous)
            return inverse;
        return inverse.Value is decimal value && UsdQuote.InvertUsdtPerUsd(value) is decimal rate
            ? new PriceResult(rate, inverse.Pair, null) : direct;
    }

    private static PriceResult GetPrice(Pair pair, Dictionary<string, PriceResult> prices) =>
        pair.Ambiguous ? new PriceResult(null, null, MarketError.Ambiguous)
            : pair.Code is { } code && prices.TryGetValue(code, out var value)
                ? value : new PriceResult(null, null, MarketError.NotFound);

    private static JsonElement Field(JsonElement entry, string name) =>
        entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement entry, string name)
    {
        var field = Field(entry, name);
        return field.ValueKind == JsonValueKind.String ? field.GetString() : null;
    }

    private readonly record struct Pair(string? Code, bool Ambiguous)
    {
        internal bool Exists => Code is not null || Ambiguous;
    }

    private readonly record struct PriceResult(decimal? Value, string? Pair, MarketError? Error);
    private readonly record struct AssetPairs(string Symbol, Pair Usd, Pair Usdt);

    private sealed record Catalog(Dictionary<(string Asset, string Quote), Pair> Pairs, DateTimeOffset ObservedUtc)
    {
        internal Pair Find(string asset, string quote) => Pairs.GetValueOrDefault((asset, quote));
    }
}

internal sealed record BinanceQuotes
{
    internal Dictionary<string, MarketPrice> Prices { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, MarketError> Errors { get; } = new(StringComparer.Ordinal);
    internal MarketFailure? Failure { get; init; }
}
