using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Newsdata.Api.Exceptions;

namespace Newsdata.Api;

/// <summary>
/// NewsData.io real-time WebSocket service.
///
/// <para>The real-time service is part of API v2, so registrations take the v2
/// filter names and responses carry the v2 envelope and article layout.</para>
///
/// <para>Registers, lists, and deletes the account's real-time queries and
/// streams the responses for a registered query. The management calls go
/// through the wrapped <see cref="NewsDataApiClient"/>. Register news with
/// <see cref="WebsocketRegisterNewsAsync"/>, or financial-market news with
/// <see cref="WebsocketRegisterMarketAsync"/> (needs market access on the
/// plan); a market registration's articles also carry
/// <see cref="ArticleV2.MarketId"/> and <see cref="ArticleV2.Ticker"/>:</para>
///
/// <code>
/// using var client = new NewsDataApiClient(new NewsDataApiClientOptions { ApiKey = key });
/// using var ws = new NewsDataApiWebSocket(client);
///
/// var registered = await ws.WebsocketRegisterNewsAsync(Params.Of().With("q", "bitcoin"));
/// var id = registered.Results.GetProperty("registration_id").GetString()!;
///
/// // Streamed articles use the v2 layout.
/// await foreach (var response in ws.StreamAsync(id))
/// {
///     foreach (var article in response.GetArticlesV2())
///         Console.WriteLine($"{article.Title} - {article.Url} ({article.Source?.Name})");
/// }
/// </code>
///
/// <para>Transient drops (network errors, server restarts, abnormal closes)
/// are reconnected automatically with a capped exponential backoff; set
/// <see cref="NewsDataApiWebSocketOptions.Reconnect"/> to <c>false</c> to stop
/// on the first disconnect. A permanent rejection always throws
/// <see cref="NewsdataWebSocketAuthException"/> and is never retried; its
/// message is the server's explanation.</para>
///
/// <para>Break out of the <c>await foreach</c>, cancel the token, or dispose
/// the instance to stop; the connection is closed either way.</para>
/// </summary>
public sealed class NewsDataApiWebSocket : IDisposable
{
    private readonly NewsDataApiClient _client;
    private readonly NewsDataApiWebSocketOptions _options;
    private readonly CancellationTokenSource _disposeCts = new();
    private bool _disposed;

    /// <summary>Construct with the default options.</summary>
    public NewsDataApiWebSocket(NewsDataApiClient client)
        : this(client, new NewsDataApiWebSocketOptions()) { }

    /// <summary>Construct with explicit connection options.</summary>
    public NewsDataApiWebSocket(NewsDataApiClient client, NewsDataApiWebSocketOptions options)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    // ---- query management -------------------------------------------------

    /// <summary>Register a real-time news query. See <see cref="NewsDataApiClient.WebsocketRegisterNewsAsync"/>.</summary>
    public Task<NewsdataResponse> WebsocketRegisterNewsAsync(
        IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => _client.WebsocketRegisterNewsAsync(p, ct);

    /// <summary>
    /// Register a real-time financial-market query; needs market access on the
    /// plan. See <see cref="NewsDataApiClient.WebsocketRegisterMarketAsync"/>.
    /// </summary>
    public Task<NewsdataResponse> WebsocketRegisterMarketAsync(
        IDictionary<string, object?>? p = null, CancellationToken ct = default)
        => _client.WebsocketRegisterMarketAsync(p, ct);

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
        => _client.WebsocketRegisterNewsAsync(p, ct);

    /// <summary>List registered queries. See <see cref="NewsDataApiClient.WebsocketFetchAsync"/>.</summary>
    public Task<NewsdataResponse> WebsocketFetchAsync(CancellationToken ct = default)
        => _client.WebsocketFetchAsync(ct);

    /// <summary>Delete a registered query. See <see cref="NewsDataApiClient.WebsocketDeleteAsync"/>.</summary>
    public Task<NewsdataResponse> WebsocketDeleteAsync(
        string registrationId, CancellationToken ct = default)
        => _client.WebsocketDeleteAsync(registrationId, ct);

    // ---- streaming --------------------------------------------------------

    private Uri BuildUri(string registrationId)
    {
        var query = "apikey=" + Uri.EscapeDataString(_client.ApiKeyForWebSocket)
                  + "&registration_id=" + Uri.EscapeDataString(registrationId);
        return new Uri(_options.BaseUrl + "?" + query);
    }

    private TimeSpan NextDelay(TimeSpan delay)
    {
        var doubled = delay + delay;
        return doubled > _options.ReconnectDelayMax ? _options.ReconnectDelayMax : doubled;
    }

    /// <summary>
    /// Connect and yield each response for <paramref name="registrationId"/>
    /// as it arrives. Responses carry <c>status</c>, <c>total_results</c> and
    /// <c>results</c>, and their articles use the v2 layout (the market layout
    /// for a market registration).
    ///
    /// <para>The error response the server sends with a refusal is never
    /// yielded: it becomes the thrown exception's message,
    /// <see cref="NewsdataWebSocketException.ErrorCode"/> and
    /// <see cref="NewsdataWebSocketException.ResponseBody"/>.</para>
    /// </summary>
    public async IAsyncEnumerable<NewsdataResponse> StreamAsync(
        string registrationId,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(registrationId))
            throw new NewsdataValidationException(
                "registrationId must be a non-empty string", "registration_id");

        var uri = BuildUri(registrationId);
        var logUrl = NewsDataApiClient.RedactApiKey(uri.ToString());
        var delay = _options.ReconnectDelay;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
        var token = linked.Token;

        while (!token.IsCancellationRequested)
        {
            var session = await ConnectAsync(uri, logUrl, token).ConfigureAwait(false);
            if (session is not null)
            {
                // Reset after a successful connect, unless the server refuses it.
                var refusedDelay = delay;
                delay = _options.ReconnectDelay;
                // The error response the server sends right before it closes a
                // refused connection. Never yielded: raised with that close.
                Refusal? refusal = null;
                using var socket = session;

                while (true)
                {
                    ReadResult read;
                    try
                    {
                        read = await ReceiveAsync(socket, _options.ReceiveTimeout, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        yield break;
                    }
                    catch (Exception ex)
                    {
                        if (socket.CloseStatus is { } status && (int)status == Constants.WsPolicyViolation)
                            throw AuthError(refusal, socket.CloseStatusDescription, ex);
                        if (!_options.Reconnect)
                        {
                            throw StreamError(refusal,
                                ex is ReceiveTimeoutException ? ex.Message : $"connection error: {Describe(ex)}", ex);
                        }
                        _client.LogFromWebSocket("warn", $"connection to {logUrl} failed ({Describe(ex)})");
                        break; // transient: back off and reconnect
                    }

                    if (read.Closed)
                    {
                        if (read.CloseStatus is not null
                            && (int)read.CloseStatus == Constants.WsPolicyViolation)
                        {
                            throw AuthError(refusal, read.CloseDescription, null);
                        }
                        if (read.CloseStatus == WebSocketCloseStatus.NormalClosure)
                        {
                            if (!_options.Reconnect) yield break;
                            break; // normal close, reconnect enabled
                        }
                        if (!_options.Reconnect)
                            throw StreamError(refusal, "connection closed", null);
                        _client.LogFromWebSocket("warn",
                            $"connection to {logUrl} closed ({(int?)read.CloseStatus}): {refusal?.Message ?? read.CloseDescription}");
                        break;
                    }

                    var parsed = Parse(read.Payload!);
                    if (parsed is null) continue; // skip malformed frames
                    if (parsed.Status == "error")
                    {
                        // Sent right before the server closes the connection:
                        // raise it with that close, and keep backing off.
                        refusal = new Refusal(read.Payload!, parsed.Results);
                        delay = refusedDelay;
                        continue;
                    }
                    yield return parsed;
                }
            }

            if (token.IsCancellationRequested) yield break;
            if (!_options.Reconnect) yield break;

            _client.LogFromWebSocket("warn", $"reconnecting to {logUrl} in {(long)delay.TotalMilliseconds}ms");
            try
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
            delay = NextDelay(delay);
        }
    }

    /// <summary>
    /// Open one connection. Returns null when the attempt failed transiently
    /// and the caller should back off and retry; throws for a permanent
    /// rejection, or for any failure when reconnect is disabled.
    /// </summary>
    private async Task<ClientWebSocket?> ConnectAsync(Uri uri, string logUrl, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        // Keep the handshake response, so a failed upgrade reports its HTTP status.
        socket.Options.CollectHttpResponseDetails = true;
        foreach (var (name, value) in _options.Headers)
            socket.Options.SetRequestHeader(name, value);

        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (_options.HandshakeTimeout > TimeSpan.Zero)
            handshakeCts.CancelAfter(_options.HandshakeTimeout);

        try
        {
            await socket.ConnectAsync(uri, handshakeCts.Token).ConfigureAwait(false);
            _client.LogFromWebSocket("info", $"connected to {logUrl}");
            return socket;
        }
        catch (Exception ex)
        {
            var status = (int)socket.HttpStatusCode; // 0 when no HTTP response arrived
            socket.Dispose();
            if (ct.IsCancellationRequested) return null;
            var cause = handshakeCts.IsCancellationRequested
                ? $"handshake timed out after {_options.HandshakeTimeout.TotalSeconds:0.###}s"
                : Describe(ex);
            HandleHandshakeFailure(ex, status, cause, logUrl);
            return null;
        }
    }

    /// <summary>
    /// Classify a failed handshake. The server itself always accepts the
    /// handshake and refuses afterwards (see <see cref="AuthError"/>); a 401 /
    /// 403 here comes from a proxy in front of it and is treated as permanent.
    /// Anything else is transient: it throws only when reconnect is disabled,
    /// otherwise it is logged so the caller backs off and retries.
    /// </summary>
    private void HandleHandshakeFailure(Exception ex, int status, string cause, string logUrl)
    {
        if (status is 401 or 403)
            throw new NewsdataWebSocketAuthException("connection rejected", ex);
        if (!_options.Reconnect)
        {
            throw new NewsdataWebSocketException(
                status != 0 ? $"handshake failed (HTTP {status})" : $"connection error: {cause}", ex);
        }
        _client.LogFromWebSocket("warn", $"connection to {logUrl} failed ({cause}); reconnecting");
    }

    /// <summary>
    /// The error for a permanent rejection. On a refusal the server accepts the
    /// handshake, sends one error response
    /// (<c>{"status":"error","results":{"message":...,"code":...}}</c>) and
    /// closes with 1008: a bad API key, unknown registration_id, or no market
    /// access for a market registration (<c>Unauthorized</c>, <c>InvalidRequest</c>), exhausted credits
    /// (<c>ApiLimitExceeded</c>, <c>ApiKeyLimitExceeded</c>), or too many devices
    /// on one registration_id (<c>DeviceLimitExceeded</c>); the close reason is
    /// that bare code. Every other close code — 1011 (server error), 1013 (the
    /// client read too slowly) — is transient.
    /// </summary>
    private static NewsdataWebSocketAuthException AuthError(Refusal? refusal, string? closeReason, Exception? cause)
    {
        var reason = string.IsNullOrEmpty(closeReason) ? null : closeReason;
        return new NewsdataWebSocketAuthException(
            refusal?.Message ?? reason ?? "connection rejected",
            cause,
            refusal?.Raw,
            refusal?.Code ?? reason);
    }

    /// <summary>A transient stream error, carrying the server's error response if any.</summary>
    private static NewsdataWebSocketException StreamError(Refusal? refusal, string fallback, Exception? cause)
        => new(refusal?.Message ?? fallback, cause, refusal?.Raw, refusal?.Code);

    /// <summary>An exception's message with its inner messages, API key redacted.</summary>
    private static string Describe(Exception ex)
    {
        var text = ex.Message;
        for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (!string.IsNullOrEmpty(inner.Message) && !text.Contains(inner.Message, StringComparison.Ordinal))
                text += ": " + inner.Message;
        }
        return NewsDataApiClient.RedactApiKey(text);
    }

    private readonly record struct ReadResult(
        bool Closed, string? Payload, WebSocketCloseStatus? CloseStatus, string? CloseDescription);

    /// <summary>Nothing arrived within <see cref="NewsDataApiWebSocketOptions.ReceiveTimeout"/>.</summary>
    private sealed class ReceiveTimeoutException : Exception
    {
        public ReceiveTimeoutException(TimeSpan timeout)
            : base($"connection lost: nothing received for {timeout.TotalSeconds:0.###}s") { }
    }

    /// <summary>
    /// Read one complete message, reassembling continuation frames. The bytes
    /// are decoded once, at the end: a multi-byte UTF-8 character can straddle
    /// two reads.
    /// </summary>
    private static async Task<ReadResult> ReceiveAsync(
        ClientWebSocket socket, TimeSpan? receiveTimeout, CancellationToken ct)
    {
        using var timeoutCts = receiveTimeout is { } limit && limit > TimeSpan.Zero
            ? CancellationTokenSource.CreateLinkedTokenSource(ct)
            : null;
        timeoutCts?.CancelAfter(receiveTimeout!.Value);
        var token = timeoutCts?.Token ?? ct;

        var buffer = new byte[8192];
        using var message = new MemoryStream();
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token)
                    .ConfigureAwait(false);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return new ReadResult(true, null, result.CloseStatus, result.CloseStatusDescription);
                }

                message.Write(buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                    return new ReadResult(false, text, null, null);
                }
            }
        }
        catch (OperationCanceledException) when (timeoutCts is not null && !ct.IsCancellationRequested)
        {
            throw new ReceiveTimeoutException(receiveTimeout!.Value);
        }
    }

    /// <summary>Parse one frame, returning null when it isn't a JSON object.</summary>
    private static NewsdataResponse? Parse(string message)
    {
        try
        {
            using var doc = JsonDocument.Parse(message);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

            var root = doc.RootElement;
            return new NewsdataResponse
            {
                Status = root.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String
                    ? s.GetString() : null,
                TotalResults = NewsDataApiClient.TotalResultsOf(root),
                Results = root.TryGetProperty("results", out var r) ? r.Clone() : default,
                NextPage = NewsDataApiClient.NextPageOf(root),
                Headers = null,
            };
        }
        catch (JsonException)
        {
            return null; // skip malformed frames
        }
    }

    /// <summary>The server's error response, kept until the close that follows it.</summary>
    private sealed class Refusal
    {
        public string Raw { get; }
        public string? Message { get; }
        public string? Code { get; }

        public Refusal(string raw, JsonElement results)
        {
            Raw = raw;
            if (results.ValueKind == JsonValueKind.String)
            {
                Message = NonEmpty(results.GetString());
            }
            else if (results.ValueKind == JsonValueKind.Object)
            {
                Message = results.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                    ? NonEmpty(m.GetString()) : null;
                Code = results.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
                    ? NonEmpty(c.GetString()) : null;
            }
        }

        private static string? NonEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>Close the active connection, ending any in-flight stream.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _disposeCts.Cancel();
        _disposeCts.Dispose();
    }
}

/// <summary>Connection options for <see cref="NewsDataApiWebSocket"/>.</summary>
public sealed class NewsDataApiWebSocketOptions
{
    /// <summary>
    /// WebSocket endpoint. Defaults to <c>wss://ws.newsdata.io/ws/event</c>;
    /// override for staging, self-hosted, or proxied environments.
    /// </summary>
    public string BaseUrl { get; set; } = Constants.WsBaseUrl;

    /// <summary>Reconnect automatically on transient drops. Default true.</summary>
    public bool Reconnect { get; set; } = true;

    /// <summary>Wait before the first reconnect; doubles after each failure.</summary>
    public TimeSpan ReconnectDelay { get; set; } = Constants.WsReconnectDelay;

    /// <summary>Upper bound on the reconnect delay.</summary>
    public TimeSpan ReconnectDelayMax { get; set; } = Constants.WsReconnectDelayMax;

    /// <summary>Bound on the opening handshake. Zero disables the timeout.</summary>
    public TimeSpan HandshakeTimeout { get; set; } = Constants.WsHandshakeTimeout;

    /// <summary>
    /// When set, a connection on which nothing arrives for this long counts as
    /// dead and is reconnected (or, with <see cref="Reconnect"/> off, throws).
    /// Off (<c>null</c>) by default: news can be minutes apart, and on .NET 8
    /// the client cannot ping the server to tell a quiet connection from a
    /// dead one, so pick a value longer than the quietest stretch you expect.
    /// </summary>
    public TimeSpan? ReceiveTimeout { get; set; }

    /// <summary>Extra HTTP headers for the opening handshake.</summary>
    public IDictionary<string, string> Headers { get; set; } = new Dictionary<string, string>();
}
