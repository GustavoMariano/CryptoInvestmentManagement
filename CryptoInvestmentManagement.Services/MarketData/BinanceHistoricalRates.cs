using System.Globalization;
using System.Text.Json;
using CryptoInvestmentManagement.Domain.Import;

namespace CryptoInvestmentManagement.Services.MarketData;

internal sealed class BinanceHistoricalRates(MarketHttpClient http)
{
    private const string Klines = "https://data-api.binance.vision/api/v3/klines";
    private const long HourMilliseconds = 3_600_000;
    private const long Window = 336 * HourMilliseconds;
    private readonly Dictionary<(string Pair, long Window), Dictionary<long, decimal>> _rates = [];
    private readonly HashSet<string> _unknownPairs = new(StringComparer.Ordinal);
    private bool _unavailable;

    internal void StopRequests() => _unavailable = true;

    internal async Task<(decimal Rate, string Source)?> InUsdAsync(string asset, DateTimeOffset? operationUtc,
        CancellationToken token)
    {
        if (asset == "USD")
            return (1m, "CSV USD");
        if (asset.Length is < 1 or > 20 || !asset.All(char.IsAsciiLetterOrDigit))
            return null;
        if (operationUtc is { } utc && utc.ToUnixTimeMilliseconds() >= 0)
        {
            long hour = utc.ToUnixTimeMilliseconds() / HourMilliseconds * HourMilliseconds;
            if (await ReadAsync(asset + "USD", hour, token).ConfigureAwait(false) is decimal usd)
                return (usd, "Binance historical USD");
            if (asset == "BRL" && await ReadAsync("USDTBRL", hour, token).ConfigureAwait(false) is decimal brl)
            {
                var anchor = await InUsdAsync("USDT", utc, token).ConfigureAwait(false);
                if (anchor is { } value && InventoryArithmetic.Average(value.Rate, brl) is decimal rate)
                    return (rate, "Binance historical USDT/BRL + " + value.Source);
            }
            if (asset is not ("USDT" or "BRL") &&
                await ReadAsync(asset + "USDT", hour, token).ConfigureAwait(false) is decimal usdt)
            {
                var anchor = await InUsdAsync("USDT", utc, token).ConfigureAwait(false);
                if (anchor is { } value && InventoryArithmetic.Value(usdt, value.Rate) is decimal rate)
                    return (rate, "Binance historical USDT + " + value.Source);
            }
        }
        return asset is "USDT" or "USDC" ? (1m, "Estimated stablecoin parity") : null;
    }

    private async Task<decimal?> ReadAsync(string pair, long hour, CancellationToken token)
    {
        long start = hour / Window * Window;
        if (_rates.TryGetValue((pair, start), out var cached))
            return cached.TryGetValue(hour, out var value) ? value : null;
        if (_unavailable || _unknownPairs.Contains(pair) || _rates.Count >= 120)
            return null;
        string url = FormattableString.Invariant($"{Klines}?symbol={pair}&interval=1h&startTime={start}&endTime={start + Window - 1}&limit=336");
        var response = await http.GetAsync(url, token).ConfigureAwait(false);
        using var document = response.Document;
        if (response.Failure?.Error is MarketError.RateLimited or MarketError.Forbidden or MarketError.Connection
            or MarketError.Dns or MarketError.Timeout or MarketError.Server)
            _unavailable = true;
        if (response.Failure?.Status == System.Net.HttpStatusCode.BadRequest)
            _unknownPairs.Add(pair);
        var rates = new Dictionary<long, decimal>();
        if (document?.RootElement is { ValueKind: JsonValueKind.Array } root && root.GetArrayLength() <= 336)
        {
            foreach (var candle in root.EnumerateArray())
            {
                if (candle.ValueKind != JsonValueKind.Array || candle.GetArrayLength() <= 6 ||
                    candle[0].ValueKind != JsonValueKind.Number || !candle[0].TryGetInt64(out long open) || open < start || open >= start + Window ||
                    open % HourMilliseconds != 0 || candle[1].ValueKind != JsonValueKind.String ||
                    !decimal.TryParse(candle[1].GetString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price) ||
                    price <= 0m || !rates.TryAdd(open, price))
                {
                    rates.Clear();
                    break;
                }
            }
        }
        _rates.Add((pair, start), rates);
        return rates.TryGetValue(hour, out var rate) ? rate : null;
    }
}
