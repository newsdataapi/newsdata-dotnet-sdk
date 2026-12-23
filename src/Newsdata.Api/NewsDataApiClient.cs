using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Newsdata.Api.Exceptions;

namespace Newsdata.Api;

/// <summary>
/// Async HTTP client for the Newsdata.io REST API.
///
/// <para>Construct with an API key (and optional <see cref="NewsDataApiClientOptions"/>).
/// All endpoint methods are async, take an optional <see cref="CancellationToken"/>,
/// and return a <see cref="NewsdataResponse"/>; failures throw subclasses of
/// <see cref="NewsdataException"/>.</para>
///
/// <para>Safe for concurrent use. Holds a single <see cref="HttpClient"/>
/// internally — disposing the client only closes that handle if the client
/// created it.</para>
/// </summary>
public sealed class NewsDataApiClient : IDisposable
{
    private readonly NewsDataApiClientOptions _options;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private static readonly Regex ApiKeyRegex =
        new(@"(apikey=)[^&]*", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public NewsDataApiClient(string apiKey, Action<NewsDataApiClientOptions>? configure = null)
        : this(BuildOptions(apiKey, configure)) { }

    public NewsDataApiClient(NewsDataApiClientOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrEmpty(_options.ApiKey))
            throw new NewsdataValidationException("apiKey must be a non-empty string", "apiKey");

        if (_options.HttpClient is not null)
        {
            _httpClient = _options.HttpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = new HttpClient { Timeout = _options.Timeout };
            _ownsHttpClient = true;
        }

        if (!_options.BaseUrl.EndsWith('/'))
            _options.BaseUrl += "/";
    }

    private static NewsDataApiClientOptions BuildOptions(string apiKey, Action<NewsDataApiClientOptions>? configure)
    {
        var opts = new NewsDataApiClientOptions { ApiKey = apiKey };
        configure?.Invoke(opts);
        return opts;
    }

    public void Dispose()
    {
        if (_ownsHttpClient) _httpClient.Dispose();
    }

    // ---- v1 endpoint methods -------------------------------------------

    /// <summary>Latest news. GET /1/latest.</summary>
    public Task<NewsdataResponse> LatestAsync(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.Latest, p ?? Params.Of(), ct);

    /// <summary>Historical news. GET /1/archive.</summary>
    public Task<NewsdataResponse> ArchiveAsync(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.Archive, p ?? Params.Of(), ct);

    /// <summary>Cryptocurrency news. GET /1/crypto.</summary>
    public Task<NewsdataResponse> CryptoAsync(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.Crypto, p ?? Params.Of(), ct);

    /// <summary>Available news sources. Single page. GET /1/sources.</summary>
    public Task<NewsdataResponse> SourcesAsync(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.Sources, p ?? Params.Of(), ct);

    /// <summary>Market / financial news. GET /1/market.</summary>
    public Task<NewsdataResponse> MarketAsync(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.Market, p ?? Params.Of(), ct);

    /// <summary>
    /// Article counts: one total, or one per time interval when
    /// <c>interval</c> is set. Requires <c>from_date</c> and <c>to_date</c>. GET /1/count.
    /// </summary>
    public Task<NewsdataResponse> CountAsync(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.Count, p ?? Params.Of(), ct);

    /// <summary>
    /// Crypto article counts: one total, or one per time interval when
    /// <c>interval</c> is set. Requires dates. GET /1/crypto/count.
    /// </summary>
    public Task<NewsdataResponse> CryptoCountAsync(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.CryptoCount, p ?? Params.Of(), ct);

    /// <summary>
    /// Market article counts: one total, or one per time interval when
    /// <c>interval</c> is set. Requires dates. GET /1/market/count.
    /// </summary>
    public Task<NewsdataResponse> MarketCountAsync(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.MarketCount, p ?? Params.Of(), ct);

    // ---- v2 endpoint methods -------------------------------------------
    //
    // v2 renames the filter vocabulary to snake_case (q_in_title,
    // exclude_country, source_priority, content, remove_duplicate, ...) and
    // folds domain/domainurl/excludedomain/excludedomainurl into source_url /
    // exclude_source_url. Responses carry total_results / next_page, which
    // NewsdataResponse exposes as TotalResults / NextPage either way.

    /// <summary>
    /// Latest news, or historical news when <paramref name="p"/> carries
    /// <c>from_date</c> / <c>to_date</c>. GET /2/news.
    /// <para>There is no /2/archive; this endpoint covers both.</para>
    /// </summary>
    public Task<NewsdataResponse> NewsV2Async(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.NewsV2, p ?? Params.Of(), ct);

    /// <summary>Market / financial news. GET /2/market.</summary>
    public Task<NewsdataResponse> MarketV2Async(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.MarketV2, p ?? Params.Of(), ct);

    /// <summary>Cryptocurrency news. GET /2/crypto.</summary>
    public Task<NewsdataResponse> CryptoV2Async(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.CryptoV2, p ?? Params.Of(), ct);

    /// <summary>Available news sources. Single page. GET /2/sources.</summary>
    public Task<NewsdataResponse> SourcesV2Async(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.SourcesV2, p ?? Params.Of(), ct);

    /// <summary>News article counts per time interval. GET /2/count/news.</summary>
    public Task<NewsdataResponse> CountNewsV2Async(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.CountNewsV2, p ?? Params.Of(), ct);

    /// <summary>Market article counts per time interval. GET /2/count/market.</summary>
    public Task<NewsdataResponse> CountMarketV2Async(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.CountMarketV2, p ?? Params.Of(), ct);

    /// <summary>Crypto article counts per time interval. GET /2/count/crypto.</summary>
    public Task<NewsdataResponse> CountCryptoV2Async(IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.CountCryptoV2, p ?? Params.Of(), ct);

    // ---- real-time query management ---------------------------------------

    /// <summary>
    /// Register a real-time WebSocket query for news.
    /// <c>POST /2/websocket/register/news</c>.
    /// <para>The real-time service is v2 only, so this takes the same filter
    /// names as <see cref="NewsV2Async"/> (<c>q</c>, <c>q_in_title</c>,
    /// <c>country</c>, <c>exclude_country</c>, <c>source_url</c>,
    /// <c>content</c>, <c>exclude_field</c>, <c>timezone</c>, …); the date,
    /// paging and sorting filters, <c>id</c> and <c>url</c> do not apply to a
    /// standing query. The streamed articles use the <see cref="NewsV2Async"/>
    /// layout. The new query's id is at
    /// <c>results.registration_id</c> — pass it to
    /// <see cref="NewsDataApiWebSocket.StreamAsync"/>.</para>
    /// <para>Registering an identical query twice throws
    /// <see cref="Exceptions.NewsdataApiException"/> with status 409; the
    /// existing id is in its response body.</para>
    /// <para>Replaces the deprecated <c>WebsocketRegisterAsync</c>.</para>
    /// </summary>
    public Task<NewsdataResponse> WebsocketRegisterNewsAsync(
        IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.WebsocketRegisterNews, p ?? Params.Of(), ct);

    /// <summary>
    /// Register a real-time WebSocket query for financial-market news.
    /// <c>POST /2/websocket/register/market</c>.
    /// <para>Needs market access on the plan; without it the server answers
    /// 403, which throws <see cref="Exceptions.NewsdataAuthException"/>. Takes
    /// the filter names of <see cref="MarketV2Async"/> that apply to a
    /// standing query, <c>market_id</c> included (listing ids such as
    /// <c>aapl-us-vy</c>); <c>category</c>, <c>exclude_category</c> and
    /// <c>region</c> are not accepted and throw
    /// <see cref="NewsdataValidationException"/> before any request.</para>
    /// <para>The streamed articles use the <see cref="MarketV2Async"/> layout:
    /// <see cref="ArticleV2.MarketId"/> and <see cref="ArticleV2.Ticker"/> are
    /// set, and there is no <see cref="ArticleV2.Category"/> or
    /// <see cref="ArticleV2Ai.Region"/>. The new query's id is at
    /// <c>results.registration_id</c>; a duplicate throws with status 409 as
    /// for <see cref="WebsocketRegisterNewsAsync"/>.</para>
    /// </summary>
    public Task<NewsdataResponse> WebsocketRegisterMarketAsync(
        IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => RequestAsync(Endpoint.WebsocketRegisterMarket, p ?? Params.Of(), ct);

    /// <summary>
    /// Deprecated: use <see cref="WebsocketRegisterNewsAsync"/> instead, or
    /// <see cref="WebsocketRegisterMarketAsync"/> for market news. This method
    /// will be removed in a future release.
    /// <para>Takes exactly the parameters of
    /// <see cref="WebsocketRegisterNewsAsync"/> and registers the same news
    /// query.</para>
    /// </summary>
    [Obsolete("WebsocketRegisterAsync is deprecated and will be removed in a future release; use WebsocketRegisterNewsAsync instead, or WebsocketRegisterMarketAsync for market news.")]
    public Task<NewsdataResponse> WebsocketRegisterAsync(
        IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => WebsocketRegisterNewsAsync(p, ct);

    /// <summary>
    /// List the account's registered real-time queries.
    /// <c>GET /2/websocket/fetch</c>.
    /// <para><c>results</c> is an array with one entry per query, each
    /// carrying its <c>registration_id</c>, its <c>stream_type</c>
    /// (<c>news</c> or <c>market</c>), the filters it was registered with
    /// (<c>query</c>), how many devices are streaming it now
    /// (<c>active_clients</c>) and when one last connected (<c>last_used</c>,
    /// UTC).</para>
    /// </summary>
    public Task<NewsdataResponse> WebsocketFetchAsync(CancellationToken ct = default)
        => RequestAsync(Endpoint.WebsocketFetch, Params.Of(), ct);

    /// <summary>
    /// Delete a registered real-time query. <c>DELETE /2/websocket/delete</c>.
    /// </summary>
    public Task<NewsdataResponse> WebsocketDeleteAsync(
        string registrationId, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(registrationId))
            throw new NewsdataValidationException(
                "registrationId must be a non-empty string", "registration_id");
        var p = new Dictionary<string, object?> { ["registration_id"] = registrationId };
        return RequestAsync(Endpoint.WebsocketDelete, p, ct);
    }

    /// <summary>The API key, for the WebSocket handshake URL.</summary>
    internal string ApiKeyForWebSocket => _options.ApiKey;

    /// <summary>Forward a log line from the WebSocket layer.</summary>
    internal void LogFromWebSocket(string level, string message) => Log(level, message);

    // ---- pagination ----------------------------------------------------

    /// <summary>
    /// Follow the <c>next_page</c> cursors (v1: <c>nextPage</c>) and return one
    /// merged response, capped at <paramref name="maxResults"/> results
    /// (0 = no cap, follow to exhaustion; a negative value throws a
    /// <see cref="NewsdataValidationException"/> before any request). A count
    /// endpoint's per-interval counts are results too, so the cap applies to
    /// them as well.
    /// </summary>
    public async Task<NewsdataResponse> ScrollAllAsync(
        string endpoint,
        IDictionary<string, object?> p,
        int maxResults = 0,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!Constants.PageableEndpoints.Contains(endpoint))
            throw new NewsdataValidationException($"ScrollAllAsync is not supported for the {endpoint} endpoint");
        if (maxResults < 0)
            throw new NewsdataValidationException(
                $"maxResults must be 0 (no cap) or positive (got {maxResults})", "maxResults");

        // Validated once: later pages only add the cursor (a rawQuery must stay
        // the only caller parameter, so it cannot be validated again with it).
        var req = Validator.ValidateAndEncode(endpoint, p);

        var merged = new List<JsonElement>();
        NewsdataResponse? last = null;
        int total = 0;

        while (true)
        {
            var resp = await SendAsync(endpoint, req, ct).ConfigureAwait(false);
            last = resp;
            if (resp.TotalResults != 0) total = resp.TotalResults;

            if (resp.Results.ValueKind == JsonValueKind.Array)
                foreach (var item in resp.Results.EnumerateArray())
                    merged.Add(item.Clone());

            var nextPage = resp.NextPage;
            if (maxResults > 0 && merged.Count >= maxResults)
            {
                if (merged.Count > maxResults) merged.RemoveRange(maxResults, merged.Count - maxResults);
                nextPage = null;
            }
            if (string.IsNullOrEmpty(nextPage)) break;
            req["page"] = nextPage;
            await DelayAsync(_options.PaginationDelay, ct).ConfigureAwait(false);
        }

        var resultsJson = merged.Count > 0
            ? JsonSerializer.SerializeToElement(merged)
            : last?.Results ?? default;

        return new NewsdataResponse
        {
            Status = "success",
            TotalResults = total,
            Results = resultsJson,
            NextPage = null,
            Headers = _options.IncludeHeaders ? last?.Headers : null,
        };
    }

    /// <summary>
    /// Asynchronous enumeration over pages. Use with <c>await foreach</c>.
    /// Break out of the loop (or pass a cancelled <see cref="CancellationToken"/>)
    /// to stop early.
    /// </summary>
    public async IAsyncEnumerable<NewsdataResponse> Paginate(
        string endpoint,
        IDictionary<string, object?> p,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!Constants.PageableEndpoints.Contains(endpoint))
            throw new NewsdataValidationException($"Paginate is not supported for the {endpoint} endpoint");

        // Validated once; later pages only add the cursor.
        var req = Validator.ValidateAndEncode(endpoint, p);

        while (true)
        {
            var resp = await SendAsync(endpoint, req, ct).ConfigureAwait(false);
            yield return resp;

            // A v1 count called without an interval answers with one object;
            // stop after it.
            if (resp.Results.ValueKind == JsonValueKind.Object) yield break;
            if (string.IsNullOrEmpty(resp.NextPage)) yield break;
            req["page"] = resp.NextPage;
            await DelayAsync(_options.PaginationDelay, ct).ConfigureAwait(false);
        }
    }

    // ---- internals -----------------------------------------------------

    private Task<NewsdataResponse> RequestAsync(string endpoint, IDictionary<string, object?> rawParams, CancellationToken ct)
        => SendAsync(endpoint, Validator.ValidateAndEncode(endpoint, rawParams), ct);

    /// <summary>Send already-validated, encoded parameters, with retries.</summary>
    private async Task<NewsdataResponse> SendAsync(string endpoint, IDictionary<string, string> validated, CancellationToken ct)
    {
        var encoded = new Dictionary<string, string>(validated) { ["apikey"] = _options.ApiKey };

        var path = Constants.EndpointPaths[endpoint];
        var url = _options.BaseUrl + path + "?" + BuildQueryString(encoded);
        var logUrl = RedactApiKey(url);
        var method = Constants.EndpointMethods.TryGetValue(endpoint, out var m) ? m : HttpMethod.Get;

        Exception? lastError = null;
        for (var attempt = 1; attempt <= Math.Max(1, _options.MaxRetries); attempt++)
        {
            Log("info", $"{method.Method} {logUrl} (attempt {attempt}/{_options.MaxRetries})");

            HttpResponseMessage response;
            try
            {
                using var requestMessage = new HttpRequestMessage(method, url);
                requestMessage.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                response = await _httpClient.SendAsync(requestMessage, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw new NewsdataNetworkException("request cancelled", new OperationCanceledException());
            }
            catch (Exception ex)
            {
                lastError = ex;
                if (attempt >= _options.MaxRetries)
                    throw new NewsdataNetworkException($"network error: {ex.Message}", ex);
                Log("warn", $"network error: {ex.Message}");
                await DelayAsync(Backoff(attempt), ct).ConfigureAwait(false);
                continue;
            }

            string body;
            using (response)
            {
                body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var status = (int)response.StatusCode;

                JsonDocument? doc = null;
                try
                {
                    doc = string.IsNullOrEmpty(body) ? null : JsonDocument.Parse(body);
                }
                catch (JsonException)
                {
                    if (status >= 500 && attempt < _options.MaxRetries)
                    {
                        Log("warn", $"non-JSON response (status {status})");
                        await DelayAsync(Backoff(attempt), ct).ConfigureAwait(false);
                        continue;
                    }
                    throw new NewsdataApiException(
                        $"non-JSON response from API (status {status})", status, body);
                }

                using (doc)
                {
                    var hasResults = doc is not null
                        && doc.RootElement.TryGetProperty("results", out var resultsProbe)
                        && resultsProbe.ValueKind != JsonValueKind.Null
                        && resultsProbe.ValueKind != JsonValueKind.Undefined;

                    if (status == 200
                        && doc is not null
                        && doc.RootElement.TryGetProperty("status", out var statusEl)
                        && statusEl.ValueKind == JsonValueKind.String
                        && statusEl.GetString() == "success"
                        && (hasResults || Constants.ResultsOptional.Contains(endpoint)))
                    {
                        var resultsEl = hasResults
                            ? doc.RootElement.GetProperty("results")
                            : default;
                        return new NewsdataResponse
                        {
                            Status = "success",
                            TotalResults = TotalResultsOf(doc.RootElement),
                            Results = hasResults ? resultsEl.Clone() : default,
                            NextPage = NextPageOf(doc.RootElement),
                            Headers = _options.IncludeHeaders ? response.Headers : null,
                        };
                    }

                    var message = ExtractErrorMessage(doc, status);

                    if (status == 429)
                    {
                        var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
                        if (response.Headers.TryGetValues("X-APIKEY-Limit-Remaining", out var remaining))
                            Log("warn", $"X-APIKEY-Limit-Remaining: {string.Join(",", remaining)}");
                        // A 429 covers a burst limit, a rate limit, and
                        // exhausted API credits. Only the first two retry.
                        var quotaError = QuotaExhaustedError(doc);
                        if (quotaError is not null)
                            throw quotaError(message, 429, body, retryAfter);
                        // A Retry-After longer than RetryBackoffMax is left to the caller.
                        var waitTooLong = retryAfter * 1000.0 > _options.RetryBackoffMax.TotalMilliseconds;
                        if (attempt >= _options.MaxRetries || waitTooLong)
                            throw new NewsdataRateLimitException(message, 429, body, retryAfter);
                        // Retry-After is in whole seconds: one second more keeps the
                        // retry from arriving just before the limit resets. Without a
                        // usable header, the exponential backoff applies.
                        var wait = response.Headers.RetryAfter is not null
                            ? TimeSpan.FromSeconds(retryAfter + 1)
                            : Backoff(attempt);
                        Log("warn", $"429 rate limit (attempt {attempt}/{_options.MaxRetries}); sleeping {wait.TotalMilliseconds}ms");
                        await DelayAsync(wait, ct).ConfigureAwait(false);
                        continue;
                    }

                    if (status >= 500)
                    {
                        if (attempt >= _options.MaxRetries)
                            throw new NewsdataServerException(message, status, body);
                        Log("warn", $"{status} server error");
                        await DelayAsync(Backoff(attempt), ct).ConfigureAwait(false);
                        continue;
                    }

                    if (status is 401 or 403)
                        throw new NewsdataAuthException(message, status, body);

                    // Other 4xx — never retried.
                    throw new NewsdataApiException(message, status, body);
                }
            }
        }
        throw new NewsdataException(
            $"request to {endpoint} did not complete (maxRetries={_options.MaxRetries}, lastError={lastError})");
    }

    private TimeSpan Backoff(int attempt)
    {
        var ms = _options.RetryBackoff.TotalMilliseconds * Math.Pow(2, attempt - 1);
        // A zero (or negative) RetryBackoff means no wait.
        var cappedMs = Math.Min(Math.Max(ms, 0), _options.RetryBackoffMax.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(cappedMs);
    }

    private static Task DelayAsync(TimeSpan duration, CancellationToken ct)
        => duration <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(duration, ct);

    private void Log(string level, string message)
        => _options.Logger?.Invoke(level, $"[newsdataapi] {message}");

    private static string BuildQueryString(IDictionary<string, string> parameters)
    {
        var sb = new System.Text.StringBuilder();
        var first = true;
        foreach (var kv in parameters)
        {
            if (!first) sb.Append('&');
            first = false;
            sb.Append(Uri.EscapeDataString(kv.Key));
            sb.Append('=');
            sb.Append(Uri.EscapeDataString(kv.Value));
        }
        return sb.ToString();
    }

    /// <summary>Replace the <c>apikey</c> parameter's value with <c>REDACTED</c>.</summary>
    public static string RedactApiKey(string url) =>
        ApiKeyRegex.Replace(url, "${1}REDACTED");

    internal static int ParseRetryAfter(RetryConditionHeaderValue? retryAfter)
    {
        if (retryAfter is null) return 0;
        if (retryAfter.Delta is { } delta)
            return Math.Max(0, (int)delta.TotalSeconds);
        if (retryAfter.Date is { } date)
        {
            var seconds = (int)(date - DateTimeOffset.UtcNow).TotalSeconds;
            return Math.Max(0, seconds);
        }
        return 0;
    }

    /// <summary>
    /// The factory for the exception to throw when a 429 body's
    /// <c>results.code</c> is one of <see cref="Constants.QuotaExhaustedCodes"/>
    /// (the API credits are exhausted, or every real-time registration slot is
    /// in use), or <c>null</c> for any other 429 (a transient rate limit, which
    /// may be retried).
    /// </summary>
    private static Func<string, int, string?, int, NewsdataRateLimitException>? QuotaExhaustedError(
        JsonDocument? doc)
    {
        if (doc is null) return null;
        if (!doc.RootElement.TryGetProperty("results", out var results)
            || results.ValueKind != JsonValueKind.Object) return null;
        if (!results.TryGetProperty("code", out var code)
            || code.ValueKind != JsonValueKind.String) return null;
        var value = code.GetString();
        if (value is null || !Constants.QuotaExhaustedCodes.Contains(value)) return null;
        return Constants.QuotaExhaustedErrors.TryGetValue(value, out var factory) ? factory : null;
    }

    /// <summary>
    /// The result total from either envelope spelling: <c>total_results</c>
    /// (v2) or <c>totalResults</c> (v1).
    /// </summary>
    internal static int TotalResultsOf(JsonElement root)
    {
        if (root.TryGetProperty("total_results", out var v2El) && v2El.TryGetInt32(out var v2))
            return v2;
        return root.TryGetProperty("totalResults", out var v1El) && v1El.TryGetInt32(out var v1)
            ? v1 : 0;
    }

    /// <summary>
    /// The paging cursor from either envelope spelling: <c>next_page</c> (v2)
    /// or <c>nextPage</c> (v1).
    /// </summary>
    internal static string? NextPageOf(JsonElement root)
    {
        if (root.TryGetProperty("next_page", out var v2El)
            && v2El.ValueKind == JsonValueKind.String)
            return v2El.GetString();
        return root.TryGetProperty("nextPage", out var v1El)
            && v1El.ValueKind == JsonValueKind.String ? v1El.GetString() : null;
    }

    private static string ExtractErrorMessage(JsonDocument? doc, int status)
    {
        if (doc is not null)
        {
            if (doc.RootElement.TryGetProperty("results", out var results)
                && results.ValueKind == JsonValueKind.Object
                && results.TryGetProperty("message", out var nestedMsg)
                && nestedMsg.ValueKind == JsonValueKind.String)
            {
                return nestedMsg.GetString() ?? $"API request failed with HTTP {status}";
            }
            if (doc.RootElement.TryGetProperty("message", out var rootMsg)
                && rootMsg.ValueKind == JsonValueKind.String)
            {
                return rootMsg.GetString() ?? $"API request failed with HTTP {status}";
            }
        }
        return $"API request failed with HTTP {status}";
    }
}

/// <summary>Configuration for <see cref="NewsDataApiClient"/>.</summary>
public sealed class NewsDataApiClientOptions
{
    /// <summary>Your Newsdata.io API key (required).</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>
    /// API root, without a version segment. Default: <c>https://newsdata.io/api/</c>;
    /// the endpoint paths add <c>2/…</c> (or <c>1/…</c> for the v1 methods).
    /// </summary>
    public string BaseUrl { get; set; } = Constants.BaseUrl;

    /// <summary>Per-request timeout. Default: 30 seconds.</summary>
    public TimeSpan Timeout { get; set; } = Constants.DefaultRequestTimeout;

    /// <summary>Total attempts (1 = no retry). Default: 5.</summary>
    public int MaxRetries { get; set; } = Constants.DefaultMaxRetries;

    /// <summary>Base for exponential backoff between retries. Default: 2s.</summary>
    public TimeSpan RetryBackoff { get; set; } = Constants.DefaultRetryBackoff;

    /// <summary>Cap on any single backoff sleep. Default: 60s.</summary>
    public TimeSpan RetryBackoffMax { get; set; } = Constants.DefaultRetryBackoffMax;

    /// <summary>Delay between pages in scroll / paginate. Default: 1s.</summary>
    public TimeSpan PaginationDelay { get; set; } = Constants.DefaultPaginationDelay;

    /// <summary>If true, the response headers are attached to each <see cref="NewsdataResponse"/>.</summary>
    public bool IncludeHeaders { get; set; }

    /// <summary>
    /// Inject a custom <see cref="HttpClient"/> (proxies, mTLS, etc.).
    /// The SDK will not dispose it (the caller owns it).
    /// </summary>
    public HttpClient? HttpClient { get; set; }

    /// <summary>
    /// Optional callback for log lines: <c>(level, message)</c>. Levels are
    /// <c>"info"</c> / <c>"warn"</c>. The API key is redacted from logged URLs.
    /// </summary>
    public Action<string, string>? Logger { get; set; }
}
