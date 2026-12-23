using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Newsdata.Api;
using Newsdata.Api.Exceptions;
using Xunit;

namespace Newsdata.Api.Tests;

/// <summary>The 429 retry rule, the backoff floor, rawQuery across pages, which endpoints page, and v2 count paging.</summary>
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

    // ---- which endpoints page --------------------------------------------------

    public static TheoryData<string> PageableEndpoints => new()
    {
        Endpoint.Latest, Endpoint.Archive, Endpoint.Crypto, Endpoint.Market,
        Endpoint.Count, Endpoint.CryptoCount, Endpoint.MarketCount,
        Endpoint.NewsV2, Endpoint.MarketV2, Endpoint.CryptoV2,
        Endpoint.CountNewsV2, Endpoint.CountMarketV2, Endpoint.CountCryptoV2,
    };

    public static TheoryData<string> NonPageableEndpoints => new()
    {
        Endpoint.Sources, Endpoint.SourcesV2,
        Endpoint.WebsocketRegisterNews, Endpoint.WebsocketRegisterMarket,
#pragma warning disable CS0618 // deliberate: the deprecated identifier is still rejected
        Endpoint.WebsocketRegister,
#pragma warning restore CS0618
        Endpoint.WebsocketFetch, Endpoint.WebsocketDelete,
    };

    private static Params PagingParams(string endpoint)
    {
        var p = Params.Of().With("q", "x");
        return Constants.RequiresDateRange.Contains(endpoint)
            ? p.With("from_date", "2026-11-01").With("to_date", "2026-11-02")
            : p;
    }

    [Theory]
    [MemberData(nameof(NonPageableEndpoints))]
    public async Task ScrollAllAsync_rejects_an_endpoint_that_does_not_page(string endpoint)
    {
        var handler = TwoV2Pages();
        using var client = Client(handler);

        var err = await Assert.ThrowsAsync<NewsdataValidationException>(
            () => client.ScrollAllAsync(endpoint, Params.Of()));

        Assert.Equal($"ScrollAllAsync is not supported for the {endpoint} endpoint", err.Message);
        Assert.Empty(handler.Calls);
    }

    [Theory]
    [MemberData(nameof(NonPageableEndpoints))]
    public async Task Paginate_rejects_an_endpoint_that_does_not_page(string endpoint)
    {
        var handler = TwoV2Pages();
        using var client = Client(handler);

        var err = await Assert.ThrowsAsync<NewsdataValidationException>(async () =>
        {
            await foreach (var _ in client.Paginate(endpoint, Params.Of())) { }
        });

        Assert.Equal($"Paginate is not supported for the {endpoint} endpoint", err.Message);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task ScrollAllAsync_rejects_a_null_endpoint()
    {
        var handler = TwoV2Pages();
        using var client = Client(handler);

        var err = await Assert.ThrowsAsync<ArgumentNullException>(
            () => client.ScrollAllAsync(null!, Params.Of()));

        Assert.Equal("endpoint", err.ParamName);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task Paginate_rejects_a_null_endpoint()
    {
        var handler = TwoV2Pages();
        using var client = Client(handler);

        var err = await Assert.ThrowsAsync<ArgumentNullException>(async () =>
        {
            await foreach (var _ in client.Paginate(null!, Params.Of())) { }
        });

        Assert.Equal("endpoint", err.ParamName);
        Assert.Empty(handler.Calls);
    }

    // ---- the ScrollAllAsync cap ------------------------------------------------

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public async Task ScrollAllAsync_rejects_a_negative_maxResults(int maxResults)
    {
        var handler = TwoV2Pages();
        using var client = Client(handler);

        var err = await Assert.ThrowsAsync<NewsdataValidationException>(
            () => client.ScrollAllAsync(Endpoint.NewsV2, Params.Of().With("q", "x"), maxResults));

        Assert.Contains("maxResults", err.Message);
        Assert.Equal("maxResults", err.Param);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task ScrollAllAsync_with_a_zero_maxResults_follows_every_page()
    {
        var handler = TwoV2Pages();
        using var client = Client(handler);

        var merged = await client.ScrollAllAsync(Endpoint.NewsV2, Params.Of().With("q", "x"), maxResults: 0);

        Assert.Equal(2, merged.Results.GetArrayLength());
        Assert.Equal(2, handler.Calls.Count);
    }

    [Theory]
    [MemberData(nameof(PageableEndpoints))]
    public async Task Both_helpers_page_every_news_and_count_endpoint(string endpoint)
    {
        var scrollHandler = TwoV2Pages();
        using (var client = Client(scrollHandler))
        {
            var merged = await client.ScrollAllAsync(endpoint, PagingParams(endpoint));
            Assert.Equal(2, merged.Results.GetArrayLength());
        }
        Assert.Equal(2, scrollHandler.Calls.Count);
        Assert.Contains("page=p2", scrollHandler.Calls[1].Query);

        var pageHandler = TwoV2Pages();
        using (var client = Client(pageHandler))
        {
            var pages = 0;
            await foreach (var _ in client.Paginate(endpoint, PagingParams(endpoint))) pages++;
            Assert.Equal(2, pages);
        }
        Assert.Contains("page=p2", pageHandler.Calls[1].Query);
    }

    // ---- v2 count across pages (Results is always a per-interval array) --------

    private static readonly string[] CountBuckets =
    {
        "2026-11-29T15:00:00Z", "2026-11-29T14:00:00Z", "2026-11-29T13:00:00Z",
        "2026-11-29T12:00:00Z", "2026-11-29T11:00:00Z",
    };

    private static string Bucket(int i) => $"{{\"date_time\":\"{CountBuckets[i]}\",\"count\":{16 + i}}}";

    private static ScriptedHandler TwoV2CountPages() => new(n => Resp(HttpStatusCode.OK, n == 1
        ? $"{{\"status\":\"success\",\"total_results\":4352,\"results\":[{Bucket(0)},{Bucket(1)},{Bucket(2)}],\"next_page\":\"1795784400000000000\"}}"
        : $"{{\"status\":\"success\",\"total_results\":4352,\"results\":[{Bucket(3)},{Bucket(4)}],\"next_page\":null}}"));

    private static void AssertBuckets(JsonElement results, int expected)
    {
        Assert.Equal(JsonValueKind.Array, results.ValueKind);
        Assert.Equal(expected, results.GetArrayLength());
        for (var i = 0; i < expected; i++)
        {
            Assert.Equal(CountBuckets[i], results[i].GetProperty("date_time").GetString());
            Assert.Equal(16 + i, results[i].GetProperty("count").GetInt32());
        }
    }

    [Fact]
    public async Task ScrollAllAsync_merges_the_v2_count_buckets_across_pages()
    {
        var handler = TwoV2CountPages();
        using var client = Client(handler);

        var merged = await client.ScrollAllAsync(Endpoint.CountNewsV2,
            Params.Of().With("q", "x").With("interval", "hour"));

        AssertBuckets(merged.Results, 5);
        Assert.Equal(4352, merged.TotalResults);
        Assert.Null(merged.GetAggregate());
        Assert.Equal(2, handler.Calls.Count);
        Assert.EndsWith("/2/count/news", handler.Calls[1].AbsolutePath);
        Assert.Contains("page=1795784400000000000", handler.Calls[1].Query);
    }

    [Fact]
    public async Task ScrollAllAsync_caps_the_v2_count_buckets()
    {
        using var client = Client(TwoV2CountPages());

        var merged = await client.ScrollAllAsync(Endpoint.CountNewsV2,
            Params.Of().With("q", "x").With("interval", "hour"), maxResults: 4);

        AssertBuckets(merged.Results, 4);
    }

    [Fact]
    public async Task Paginate_yields_each_v2_count_page()
    {
        using var client = Client(TwoV2CountPages());

        var pages = new List<NewsdataResponse>();
        await foreach (var page in client.Paginate(Endpoint.CountNewsV2,
            Params.Of().With("q", "x").With("interval", "hour"))) pages.Add(page);

        Assert.Equal(2, pages.Count);
        AssertBuckets(pages[0].Results, 3);
        Assert.Equal(2, pages[1].Results.GetArrayLength());
        Assert.Equal(CountBuckets[3], pages[1].Results[0].GetProperty("date_time").GetString());
        Assert.Equal(CountBuckets[4], pages[1].Results[1].GetProperty("date_time").GetString());
    }
}
