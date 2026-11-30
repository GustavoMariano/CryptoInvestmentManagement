using System.Net;
using System.Text;

namespace CryptoInvestmentManagement.Mobile.Diagnostics;

internal sealed class PocClock : TimeProvider
{
    public static readonly DateTimeOffset Initial = new(2025, 1, 1, 23, 30, 0, TimeSpan.Zero);
    public DateTimeOffset UtcNow { get; set; } = Initial;
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
    public override DateTimeOffset GetUtcNow() => UtcNow;
    public override TimeZoneInfo LocalTimeZone => Zone;
}

internal enum MarketScenario { Valid, Invalid, RateLimited, Offline, Paused }

internal sealed class SyntheticMarket : HttpMessageHandler
{
    internal const string Host = "data-api.binance.vision";
    private const string Catalog = """
        {"symbols":[
          {"symbol":"BTCUSD","baseAsset":"BTC","quoteAsset":"USD","status":"TRADING","isSpotTradingAllowed":true},
          {"symbol":"ETHUSDT","baseAsset":"ETH","quoteAsset":"USDT","status":"TRADING","isSpotTradingAllowed":true},
          {"symbol":"USDTUSD","baseAsset":"USDT","quoteAsset":"USD","status":"TRADING","isSpotTradingAllowed":true}
        ]}
        """;
    private const string Tickers = """
        [{"symbol":"BTCUSD","price":"40"},{"symbol":"ETHUSDT","price":"30"},{"symbol":"USDTUSD","price":"1.25"}]
        """;

    public MarketScenario Scenario { get; set; }
    public int Requests { get; private set; }
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Requests++;
        var uri = request.RequestUri;
        if (request.Method != HttpMethod.Get || uri is null || uri.Scheme != "https" || uri.Host != Host ||
            request.Content is not null || request.Headers.Authorization is not null ||
            uri.PathAndQuery is not ("/api/v3/exchangeInfo?symbolStatus=TRADING&permissions=SPOT&showPermissionSets=false" or
                "/api/v3/ticker/price?symbolStatus=TRADING"))
            throw new InvalidOperationException("Unexpected request to the synthetic Binance transport.");

        if (Scenario == MarketScenario.Offline)
            throw new HttpRequestException("Synthetic offline transport.");
        if (Scenario == MarketScenario.Paused)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
        }
        if (Scenario == MarketScenario.RateLimited)
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30)) }
            };

        var json = uri.AbsolutePath switch
        {
            "/api/v3/exchangeInfo" => Catalog,
            "/api/v3/ticker/price" when Scenario == MarketScenario.Invalid => """[{"symbol":"BTCUSD","price":40}]""",
            "/api/v3/ticker/price" => Tickers,
            _ => throw new InvalidOperationException("Unexpected Binance endpoint.")
        };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
