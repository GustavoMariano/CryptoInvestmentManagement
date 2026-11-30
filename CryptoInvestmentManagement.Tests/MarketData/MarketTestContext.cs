using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using CryptoInvestmentManagement.Infra.Cache;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Tests.Storage;

namespace CryptoInvestmentManagement.Tests.MarketData;

internal sealed class MarketTestContext : IDisposable
{
    internal const string Host = "data-api.binance.vision";
    internal const string CatalogPath = "/api/v3/exchangeInfo";
    internal const string TickerPath = "/api/v3/ticker/price";
    private readonly TemporaryWallet _files = new();
    private readonly List<HttpClient> _clients = [];

    internal ControlledClock Clock { get; } = new();
    internal MarketQuoteCache Cache => new(Path);
    internal string Path => _files.PathFor("market.db");

    internal MarketQuoteService Service(Func<Uri, CancellationToken, Task<HttpResponseMessage>> response,
        out ScriptedHandler handler, MarketQuoteOptions? options = null)
    {
        handler = new(response);
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _clients.Add(client);
        return new MarketQuoteService(client, Cache, options ?? Options, Clock);
    }

    internal MarketQuoteService Service(Func<Uri, HttpResponseMessage> response, out ScriptedHandler handler) =>
        Service((uri, _) => Task.FromResult(response(uri)), out handler);

    internal static MarketQuoteOptions Options { get; } = new()
    {
        RequestSpacing = TimeSpan.Zero,
        MaxRetryDelay = TimeSpan.FromSeconds(3)
    };

    internal static HttpResponseMessage Json(string content, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(content, Encoding.UTF8, "application/json") };

    internal static string Market(string pair, string @base, string quote, bool spot = true, string status = "TRADING") =>
        JsonSerializer.Serialize(new { symbol = pair, baseAsset = @base, quoteAsset = quote, status, isSpotTradingAllowed = spot });

    internal static HttpResponseMessage Catalog(params string[] markets) =>
        Json("{\"symbols\":[" + string.Join(",", markets) + "]}");

    internal static HttpResponseMessage Tickers(params (string Pair, string Price)[] prices) =>
        Json(JsonSerializer.Serialize(prices.Select(price => new { symbol = price.Pair, price = price.Price })));

    internal static HttpResponseMessage BtcCatalog() => Catalog(Market("BTCUSD", "BTC", "USD"));

    public void Dispose()
    {
        foreach (var client in _clients)
            client.Dispose();
        _files.Dispose();
    }
}

internal sealed class ScriptedHandler(Func<Uri, CancellationToken, Task<HttpResponseMessage>> response)
    : HttpMessageHandler
{
    private readonly ConcurrentQueue<Uri> _requests = new();
    internal Uri[] Requests => _requests.ToArray();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        _requests.Enqueue(uri);
        return response(uri, cancellationToken);
    }
}

internal sealed class ControlledClock : TimeProvider
{
    private readonly List<ClockTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 11, 28, 14, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow()
    {
        lock (_timers)
            return _now;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ClockTimer(this, callback, state);
        lock (_timers)
        {
            _timers.Add(timer);
            timer.Change(dueTime, period);
        }
        return timer;
    }

    internal void Advance(TimeSpan interval)
    {
        ClockTimer[] expired;
        lock (_timers)
        {
            _now += interval;
            expired = _timers.Where(timer => timer.Due <= _now).ToArray();
            foreach (var timer in expired)
                timer.Due = timer.Period == Timeout.InfiniteTimeSpan ? null : _now + timer.Period;
        }

        foreach (var timer in expired)
            timer.Callback(timer.State);
    }

    private sealed class ClockTimer(ControlledClock owner, TimerCallback callback, object? state) : ITimer
    {
        private bool _disposed;
        internal DateTimeOffset? Due { get; set; }
        internal TimeSpan Period { get; private set; }
        internal TimerCallback Callback { get; } = callback;
        internal object? State { get; } = state;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._timers)
            {
                if (_disposed)
                    return false;
                Period = period;
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner._now + dueTime;
                return true;
            }
        }

        public void Dispose()
        {
            lock (owner._timers)
            {
                _disposed = true;
                owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
