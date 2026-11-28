using System.Net;
using System.Text.Json;

namespace CryptoInvestmentManagement.Services.MarketData;

internal sealed class MarketHttpClient(HttpClient client, TimeProvider clock, MarketQuoteOptions options)
{
    private DateTimeOffset _nextRequestUtc;
    private MarketFailure? _deferral;

    internal async Task<JsonFetch> GetAsync(string uri, CancellationToken cancellation)
    {
        for (var attempt = 0; ; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            var now = clock.GetUtcNow();
            if (_deferral is { RetryAtUtc: { } resume } && resume > now)
                return new JsonFetch(null, _deferral, now, now);
            if (_nextRequestUtc > now)
                await Task.Delay(_nextRequestUtc - now, clock, cancellation).ConfigureAwait(false);

            var started = clock.GetUtcNow();
            _nextRequestUtc = started + options.RequestSpacing;
            var result = await SendAsync(uri, started, cancellation).ConfigureAwait(false);
            if (result.Failure is { RetryAtUtc: not null } delayed)
                _deferral = delayed;

            if (attempt != 0 || result.Failure is not { } failure || !CanRetry(failure))
                return result;

            var delay = failure.RetryAtUtc - clock.GetUtcNow() ?? options.RequestSpacing;
            if (delay > options.MaxRetryDelay)
                return result;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, clock, cancellation).ConfigureAwait(false);
        }
    }

    private async Task<JsonFetch> SendAsync(string uri, DateTimeOffset started, CancellationToken cancellation)
    {
        using var timeout = new CancellationTokenSource(options.RequestTimeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        try
        {
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var status = response.StatusCode;
                var error = status switch
                {
                    HttpStatusCode.Unauthorized => MarketError.Unauthorized,
                    HttpStatusCode.Forbidden or HttpStatusCode.UnavailableForLegalReasons => MarketError.Forbidden,
                    HttpStatusCode.NotFound => MarketError.NotFound,
                    HttpStatusCode.TooManyRequests or (HttpStatusCode)418 => MarketError.RateLimited,
                    HttpStatusCode.RequestTimeout => MarketError.Timeout,
                    _ when (int)status >= 500 => MarketError.Server,
                    _ => MarketError.Http
                };
                var now = clock.GetUtcNow();
                var after = response.Headers.RetryAfter;
                DateTimeOffset? retryAt = error is MarketError.RateLimited or MarketError.Server
                    ? after?.Date ?? (after?.Delta is { } delay ? now + delay : null)
                    : null;
                if (error == MarketError.RateLimited && (retryAt is null || retryAt <= now))
                    retryAt = now + TimeSpan.FromMinutes(1);
                return Failed(new MarketFailure(error, status, RetryAtUtc: retryAt));
            }

            await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, linked.Token).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            var document = await JsonDocument.ParseAsync(stream, cancellationToken: linked.Token).ConfigureAwait(false);
            return new JsonFetch(document, null, started, clock.GetUtcNow());
        }
        catch (OperationCanceledException error) when (!cancellation.IsCancellationRequested)
        {
            return Failed(new MarketFailure(MarketError.Timeout, Cause: error));
        }
        catch (HttpRequestException error)
        {
            var kind = error.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => MarketError.Dns,
                HttpRequestError.InvalidResponse or HttpRequestError.ConfigurationLimitExceeded => MarketError.InvalidResponse,
                _ => MarketError.Connection
            };
            return Failed(new MarketFailure(kind, error.StatusCode, error));
        }
        catch (IOException error)
        {
            return Failed(new MarketFailure(MarketError.Connection, Cause: error));
        }
        catch (JsonException error)
        {
            return Failed(new MarketFailure(MarketError.InvalidResponse, Cause: error));
        }

        JsonFetch Failed(MarketFailure failure)
        {
            cancellation.ThrowIfCancellationRequested();
            return new JsonFetch(null, failure, started, clock.GetUtcNow());
        }
    }

    private static bool CanRetry(MarketFailure error) =>
        error.Status != (HttpStatusCode)418 &&
        error.Error is MarketError.Connection or MarketError.Dns or MarketError.Timeout or MarketError.Server or MarketError.RateLimited;
}

internal readonly record struct JsonFetch(JsonDocument? Document, MarketFailure? Failure,
    DateTimeOffset StartedUtc, DateTimeOffset ReceivedUtc);
