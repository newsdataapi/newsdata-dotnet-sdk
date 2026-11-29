using System.Diagnostics;
using System.Net;
using System.Text;
using Newsdata.Api;
using Newsdata.Api.Exceptions;
using Xunit;

namespace Newsdata.Api.Tests;

/// <summary>The 429 retry rule, the backoff floor, and rawQuery across pages.</summary>
public class RetryAndPagingTests
{
    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Func<int, HttpResponseMessage> _responder;
        public List<Uri> Calls { get; } = new();

        public ScriptedHandler(Func<int, HttpResponseMessage> responder) => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add(request.RequestUri!);
            return Task.FromResult(_responder(Calls.Count));
        }
    }

    private static HttpResponseMessage Resp(HttpStatusCode status, string body, string? retryAfter = null)
    {
        var msg = new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (retryAfter is not null) msg.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return msg;
    }

    private const string SlowDown =
        "{\"status\":\"error\",\"results\":{\"message\":\"slow down\",\"code\":\"RateLimitExceeded\"}}";

    private const string Ok = "{\"status\":\"success\",\"totalResults\":1,\"results\":[{\"title\":\"recovered\"}]}";

    private static NewsDataApiClient Client(ScriptedHandler handler, Action<NewsDataApiClientOptions>? cfg = null)
    {
        var options = new NewsDataApiClientOptions
        {
            ApiKey = "key",
            HttpClient = new HttpClient(handler),
            MaxRetries = 3,
            RetryBackoff = TimeSpan.FromMilliseconds(1),
            PaginationDelay = TimeSpan.Zero,
            // RetryBackoffMax stays at its 60 s default unless cfg changes it.
        };
        cfg?.Invoke(options);
        return new NewsDataApiClient(options);
    }

    // ---- 429 Retry-After -----------------------------------------------------

    [Fact(Timeout = 10000)]
    public async Task A_Retry_After_longer_than_RetryBackoffMax_throws_at_once()
    {
        var handler = new ScriptedHandler(n => n == 1
            ? Resp((HttpStatusCode)429, SlowDown, "615")
            : Resp(HttpStatusCode.OK, Ok));
        using var client = Client(handler);

        var watch = Stopwatch.StartNew();
        var err = await Assert.ThrowsAsync<NewsdataRateLimitException>(() =>
            client.LatestAsync(Params.Of().With("q", "x")));

        Assert.Equal(615, err.RetryAfter);
        Assert.Single(handler.Calls);
        Assert.True(watch.ElapsedMilliseconds < 2000, $"took {watch.ElapsedMilliseconds} ms");
    }

    [Fact(Timeout = 10000)]
    public async Task Retry_After_zero_waits_one_second_before_retrying()
    {
        var handler = new ScriptedHandler(n => n == 1
            ? Resp((HttpStatusCode)429, SlowDown, "0")
            : Resp(HttpStatusCode.OK, Ok));
        using var client = Client(handler);

        var watch = Stopwatch.StartNew();
        var resp = await client.LatestAsync(Params.Of().With("q", "x"));

        Assert.Equal("recovered", resp.Results[0].GetProperty("title").GetString());
        Assert.Equal(2, handler.Calls.Count);
        Assert.True(watch.ElapsedMilliseconds >= 990, $"retried after {watch.ElapsedMilliseconds} ms");
    }

    // ---- backoff --------------------------------------------------------------

    [Fact(Timeout = 10000)]
    public async Task A_zero_RetryBackoff_means_no_wait()
    {
        var handler = new ScriptedHandler(n => n == 1
            ? Resp(HttpStatusCode.ServiceUnavailable, "{\"status\":\"error\"}")
            : Resp(HttpStatusCode.OK, Ok));
        using var client = Client(handler, o =>
        {
            o.RetryBackoff = TimeSpan.Zero;
            o.RetryBackoffMax = TimeSpan.FromSeconds(3);
        });

        var watch = Stopwatch.StartNew();
        await client.LatestAsync(Params.Of().With("q", "x"));

        Assert.Equal(2, handler.Calls.Count);
        Assert.True(watch.ElapsedMilliseconds < 1000, $"waited {watch.ElapsedMilliseconds} ms");
    }

    // ---- rawQuery across pages -------------------------------------------------

    private static ScriptedHandler TwoV2Pages() => new(n => Resp(HttpStatusCode.OK, n == 1
        ? "{\"status\":\"success\",\"total_results\":2,\"results\":[{\"id\":\"a\"}],\"next_page\":\"p2\"}"
        : "{\"status\":\"success\",\"total_results\":2,\"results\":[{\"id\":\"b\"}],\"next_page\":null}"));

    [Fact]
    public async Task ScrollAllAsync_with_rawQuery_follows_the_page_cursor()
    {
        var handler = TwoV2Pages();
        using var client = Client(handler);

        var merged = await client.ScrollAllAsync(Endpoint.NewsV2,
            Params.Of().With("rawQuery", "q=bitcoin&language=en"));

        Assert.Equal(2, merged.Results.GetArrayLength());
        Assert.Equal(2, handler.Calls.Count);
        Assert.Contains("page=p2", handler.Calls[1].Query);
        Assert.Contains("q=bitcoin", handler.Calls[1].Query);
    }

    [Fact]
    public async Task Paginate_with_rawQuery_follows_the_page_cursor()
    {
        var handler = TwoV2Pages();
        using var client = Client(handler);

        var pages = 0;
        await foreach (var _ in client.Paginate(Endpoint.NewsV2,
            Params.Of().With("rawQuery", "q=bitcoin&language=en"))) pages++;

        Assert.Equal(2, pages);
        Assert.Contains("page=p2", handler.Calls[1].Query);
        Assert.Contains("language=en", handler.Calls[1].Query);
    }
}
