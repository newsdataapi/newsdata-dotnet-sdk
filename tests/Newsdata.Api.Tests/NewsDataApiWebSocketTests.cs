using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Newsdata.Api;
using Newsdata.Api.Exceptions;
using Xunit;

namespace Newsdata.Api.Tests;

/// <summary>Real-time WebSocket tests, against a local RFC 6455 mock.</summary>
public class NewsDataApiWebSocketTests
{
    private sealed class MockHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public List<HttpRequestMessage> Requests { get; } = new();

        public MockHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(_responder(request));
        }
    }

    private static HttpResponseMessage Resp(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static NewsDataApiClient ClientWith(MockHandler handler)
        => new(new NewsDataApiClientOptions
        {
            ApiKey = "key",
            HttpClient = new HttpClient(handler),
            RetryBackoff = TimeSpan.FromMilliseconds(1),
            RetryBackoffMax = TimeSpan.FromMilliseconds(1),
        });

    private static NewsDataApiClient PlainClient()
        => new(new NewsDataApiClientOptions { ApiKey = "key" });

    private static string ArticleFrame(string id, string title)
        => $"{{\"status\":\"success\",\"total_results\":1,\"results\":"
           + $"[{{\"id\":\"{id}\",\"title\":\"{title}\"}}]}}";

    private static NewsDataApiWebSocketOptions Options(string url, Action<NewsDataApiWebSocketOptions>? cfg = null)
    {
        var o = new NewsDataApiWebSocketOptions
        {
            BaseUrl = url,
            ReconnectDelay = TimeSpan.FromMilliseconds(10),
            ReconnectDelayMax = TimeSpan.FromMilliseconds(50),
        };
        cfg?.Invoke(o);
        return o;
    }

    [Fact(Timeout = 20000)]
    public async Task Streams_responses_as_they_arrive()
    {
        using var server = new MockWebSocketServer(101, async (session, n) =>
        {
            await session.SendTextAsync(ArticleFrame("a1", "one"));
            await session.SendTextAsync(ArticleFrame("a2", "two"));
            await session.HoldAsync(500);
        });

        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url, o => o.Reconnect = false));

        var titles = new List<string>();
        await foreach (var response in ws.StreamAsync("reg-1"))
        {
            titles.Add(response.GetArticlesV2()[0].Title!);
            if (titles.Count == 2) break;
        }

        Assert.Equal(new[] { "one", "two" }, titles);
    }

    [Fact(Timeout = 20000)]
    public async Task Sends_apikey_and_registration_id_in_query()
    {
        using var server = new MockWebSocketServer(101, async (session, n) =>
        {
            await session.SendTextAsync(ArticleFrame("a1", "one"));
            await session.HoldAsync(300);
        });

        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url, o => o.Reconnect = false));

        await foreach (var _ in ws.StreamAsync("reg-42")) break;

        var query = server.Queries[0];
        Assert.Contains("apikey=key", query);
        Assert.Contains("registration_id=reg-42", query);
    }

    [Fact(Timeout = 20000)]
    public async Task Skips_malformed_frames()
    {
        using var server = new MockWebSocketServer(101, async (session, n) =>
        {
            await session.SendTextAsync("not json at all");
            await session.SendTextAsync(ArticleFrame("a1", "one"));
            await session.HoldAsync(300);
        });

        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url, o => o.Reconnect = false));

        var seen = new List<string>();
        await foreach (var response in ws.StreamAsync("reg-1"))
        {
            seen.Add(response.GetArticlesV2()[0].Title!);
            break;
        }

        Assert.Equal(new[] { "one" }, seen);
    }

    [Fact(Timeout = 20000)]
    public async Task Handshake_401_is_permanent_and_not_retried()
    {
        using var server = new MockWebSocketServer(401, (session, n) => Task.CompletedTask);

        using var client = PlainClient();
        // Reconnect stays ON to prove a permanent rejection is not retried.
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url));

        await Assert.ThrowsAsync<NewsdataWebSocketAuthException>(async () =>
        {
            await foreach (var _ in ws.StreamAsync("reg-1")) { }
        });
        Assert.Equal(1, server.ConnectionCount);
    }

    [Fact(Timeout = 20000)]
    public async Task Policy_violation_close_is_permanent()
    {
        using var server = new MockWebSocketServer(101, async (session, n) =>
        {
            await session.SendCloseAsync(1008, "quota exhausted");
            await session.HoldAsync(200);
        });

        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url));

        var err = await Assert.ThrowsAsync<NewsdataWebSocketAuthException>(async () =>
        {
            await foreach (var _ in ws.StreamAsync("reg-1")) { }
        });
        Assert.Contains("quota exhausted", err.Message);
        Assert.Equal(1, server.ConnectionCount);
    }

    [Fact(Timeout = 30000)]
    public async Task Reconnects_after_a_transient_drop()
    {
        using var server = new MockWebSocketServer(101, async (session, n) =>
        {
            if (n == 1)
            {
                await session.SendCloseAsync(1011, "server restart"); // transient
                return;
            }
            await session.SendTextAsync(ArticleFrame("a1", "after-reconnect"));
            await session.HoldAsync(300);
        });

        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url));

        string? got = null;
        await foreach (var response in ws.StreamAsync("reg-1"))
        {
            got = response.GetArticlesV2()[0].Title;
            break;
        }

        Assert.Equal("after-reconnect", got);
        Assert.True(server.ConnectionCount >= 2, $"connections={server.ConnectionCount}");
    }

    [Fact(Timeout = 20000)]
    public async Task Cancelling_the_token_ends_the_stream()
    {
        using var server = new MockWebSocketServer(101, async (session, n) =>
        {
            await session.HoldAsync(3000); // hold open
        });

        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var count = 0;
        await foreach (var _ in ws.StreamAsync("reg-1", cts.Token)) count++;

        Assert.Equal(0, count); // ended without throwing
    }

    [Fact]
    public async Task Rejects_an_empty_registration_id()
    {
        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client);

        await Assert.ThrowsAsync<NewsdataValidationException>(async () =>
        {
            await foreach (var _ in ws.StreamAsync("")) { }
        });
    }

    // ---- query management -------------------------------------------------

    [Fact]
    public async Task WebsocketRegister_posts_with_news_type()
    {
        var handler = new MockHandler(_ => Resp(HttpStatusCode.OK,
            "{\"status\":\"success\",\"results\":{\"registration_id\":\"reg-9\"}}"));
        using var client = ClientWith(handler);

        var response = await client.WebsocketRegisterAsync(Params.Of().With("q", "bitcoin"));

        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        var url = handler.Requests[0].RequestUri!.ToString();
        Assert.Contains("news_type=news", url);
        Assert.Contains("q=bitcoin", url);
        Assert.Contains("websocket/register", url);
        Assert.Equal("reg-9", response.Results.GetProperty("registration_id").GetString());
    }

    [Fact]
    public async Task WebsocketRegister_does_not_mutate_caller_params()
    {
        var handler = new MockHandler(_ => Resp(HttpStatusCode.OK,
            "{\"status\":\"success\",\"results\":{}}"));
        using var client = ClientWith(handler);

        var p = Params.Of().With("q", "bitcoin");
        await client.WebsocketRegisterAsync(p);

        Assert.False(p.ContainsKey("news_type"));
    }

    [Fact]
    public async Task WebsocketFetch_uses_get()
    {
        var handler = new MockHandler(_ => Resp(HttpStatusCode.OK,
            "{\"status\":\"success\",\"total_results\":0,\"results\":[]}"));
        using var client = ClientWith(handler);

        await client.WebsocketFetchAsync();

        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
        Assert.Contains("websocket/fetch", handler.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task WebsocketDelete_uses_delete()
    {
        var handler = new MockHandler(_ => Resp(HttpStatusCode.OK,
            "{\"status\":\"success\",\"results\":{\"deleted\":true}}"));
        using var client = ClientWith(handler);

        await client.WebsocketDeleteAsync("reg-9");

        Assert.Equal(HttpMethod.Delete, handler.Requests[0].Method);
        Assert.Contains("registration_id=reg-9", handler.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task WebsocketDelete_rejects_an_empty_id()
    {
        using var client = PlainClient();
        await Assert.ThrowsAsync<NewsdataValidationException>(
            () => client.WebsocketDeleteAsync(""));
    }

    [Fact]
    public async Task Resultless_success_still_succeeds_on_websocket_endpoints()
    {
        var handler = new MockHandler(_ => Resp(HttpStatusCode.OK, "{\"status\":\"success\"}"));
        using var client = ClientWith(handler);

        var response = await client.WebsocketDeleteAsync("reg-9");
        Assert.Equal("success", response.Status);
    }

    // ---- API version 2 ----------------------------------------------------
    // The real-time service moved to API version 2: the management endpoints
    // sit under /2/, news_type names the v2 news feed, and a registration takes
    // the v2 filter vocabulary only.

    [Theory]
    [InlineData(Endpoint.WebsocketRegister, "2/websocket/register")]
    [InlineData(Endpoint.WebsocketFetch, "2/websocket/fetch")]
    [InlineData(Endpoint.WebsocketDelete, "2/websocket/delete")]
    public void Websocket_endpoints_are_under_api_version_2(string endpoint, string path)
        => Assert.Equal(path, Constants.EndpointPaths[endpoint]);

    [Fact]
    public void WsNewsType_names_the_v2_news_feed()
        => Assert.Equal("news", Constants.WsNewsType);

    [Theory]
    [InlineData("q_in_title")]
    [InlineData("q_in_meta")]
    [InlineData("exclude_country")]
    [InlineData("exclude_category")]
    [InlineData("exclude_language")]
    [InlineData("source_url")]
    [InlineData("exclude_source_url")]
    [InlineData("source_priority")]
    [InlineData("content")]
    [InlineData("remove_duplicate")]
    [InlineData("exclude_field")]
    public void Register_takes_the_v2_filter_names(string name)
        => Assert.Contains(name, Constants.Filters[Endpoint.WebsocketRegister]);

    [Theory]
    [InlineData("qintitle")]
    [InlineData("qinmeta")]
    [InlineData("excludecountry")]
    [InlineData("excludecategory")]
    [InlineData("excludelanguage")]
    [InlineData("domain")]
    [InlineData("domainurl")]
    [InlineData("excludedomain")]
    [InlineData("excludedomainurl")]
    [InlineData("prioritydomain")]
    [InlineData("full_content")]
    [InlineData("removeduplicate")]
    [InlineData("excludefield")]
    // Still no date or paging filters on a standing query.
    [InlineData("from_date")]
    [InlineData("page")]
    [InlineData("size")]
    [InlineData("sort")]
    public void Register_no_longer_takes_the_v1_filter_names(string name)
        => Assert.DoesNotContain(name, Constants.Filters[Endpoint.WebsocketRegister]);

    [Fact]
    public async Task Register_rejects_a_v1_filter_name()
    {
        using var client = PlainClient();
        await Assert.ThrowsAsync<NewsdataValidationException>(
            () => client.WebsocketRegisterAsync(Params.Of().With("qInTitle", "pizza")));
    }

    [Fact]
    public async Task Register_keeps_the_v2_source_url_mutex_group()
    {
        using var client = PlainClient();
        await Assert.ThrowsAsync<NewsdataValidationException>(
            () => client.WebsocketRegisterAsync(Params.Of()
                .With("source_url", "a.com")
                .With("exclude_source_url", "b.com")));
    }

    [Fact]
    public async Task WebsocketFetch_returns_one_flat_entry_per_query()
    {
        var handler = new MockHandler(_ => Resp(HttpStatusCode.OK,
            "{\"status\":\"success\",\"total_results\":1,\"results\":[{"
            + "\"registration_id\":\"reg-9\",\"active_clients\":2,"
            + "\"last_used\":\"2026-11-20T10:15:00Z\","
            + "\"news_type\":\"news\",\"query\":{\"q\":\"pizza\"}}]}"));
        using var client = ClientWith(handler);

        var response = await client.WebsocketFetchAsync();

        Assert.Equal(1, response.TotalResults);
        Assert.Equal(System.Text.Json.JsonValueKind.Array, response.Results.ValueKind);
        var entry = response.Results[0];
        Assert.Equal("reg-9", entry.GetProperty("registration_id").GetString());
        Assert.Equal(2, entry.GetProperty("active_clients").GetInt32());
        Assert.Equal("2026-11-20T10:15:00Z", entry.GetProperty("last_used").GetString());
        Assert.Equal("pizza", entry.GetProperty("query").GetProperty("q").GetString());
    }

    // RegistrationLimitExceeded means every registration slot the plan allows
    // is in use. It is never retried, but keeps the base exception: it is about
    // slots, not credits, so there is no dedicated subclass.
    [Fact]
    public async Task RegistrationLimitExceeded_keeps_the_base_exception()
    {
        var handler = new MockHandler(_ => Resp(HttpStatusCode.TooManyRequests,
            "{\"status\":\"error\",\"results\":{\"message\":\"limit\","
            + "\"code\":\"RegistrationLimitExceeded\"}}"));
        using var client = ClientWith(handler);

        var err = await Assert.ThrowsAnyAsync<NewsdataRateLimitException>(
            () => client.WebsocketRegisterAsync(Params.Of().With("q", "x")));

        Assert.IsType<NewsdataRateLimitException>(err);
        Assert.Single(handler.Requests);
    }

    // ---- refusals: the server's error frame ----------------------------------
    // On a refusal the server accepts the handshake, sends ONE error frame and
    // closes. The frame is never yielded; it is raised with the close.

    private static string ErrorFrame(string code, string message)
        => $"{{\"status\":\"error\",\"results\":{{\"message\":\"{message}\",\"code\":\"{code}\"}}}}";

    [Fact(Timeout = 20000)]
    public async Task A_refused_stream_raises_the_server_message_and_yields_nothing()
    {
        const string message = "Your API key is invalid or the registration was not found.";
        using var server = new MockWebSocketServer(101, async (session, n) =>
        {
            await session.SendTextAsync(ErrorFrame("Unauthorized", message));
            await session.SendCloseAsync(1008, "Unauthorized");
            await session.HoldAsync(200);
        });
        using var client = PlainClient();
        // Reconnect stays on: a permanent rejection must not be retried.
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url));

        var yielded = new List<NewsdataResponse>();
        var err = await Assert.ThrowsAsync<NewsdataWebSocketAuthException>(async () =>
        {
            await foreach (var response in ws.StreamAsync("reg-1")) yielded.Add(response);
        });

        Assert.Equal(message, err.Message);
        Assert.Equal("Unauthorized", err.ErrorCode);
        Assert.Contains("\"Unauthorized\"", err.ResponseBody ?? "");
        Assert.Empty(yielded);
        Assert.Equal(1, server.ConnectionCount);
    }

    [Fact(Timeout = 20000)]
    public async Task An_error_frame_then_close_1011_with_reconnect_off_raises_a_stream_error()
    {
        using var server = new MockWebSocketServer(101, async (session, n) =>
        {
            await session.SendTextAsync(ErrorFrame("ServerError", "Something went wrong on our side."));
            await session.SendCloseAsync(1011, "ServerError");
            await session.HoldAsync(200);
        });
        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url, o => o.Reconnect = false));

        var yielded = new List<NewsdataResponse>();
        var err = await Assert.ThrowsAsync<NewsdataWebSocketException>(async () =>
        {
            await foreach (var response in ws.StreamAsync("reg-1")) yielded.Add(response);
        });

        Assert.IsNotType<NewsdataWebSocketAuthException>(err);
        Assert.Equal("Something went wrong on our side.", err.Message);
        Assert.Equal("ServerError", err.ErrorCode);
        Assert.Empty(yielded);
    }

    [Fact(Timeout = 20000)]
    public async Task An_error_frame_then_a_normal_close_ends_quietly_with_reconnect_off()
    {
        // A clean close is not an error, even after an error frame.
        using var server = new MockWebSocketServer(101, async (session, n) =>
        {
            await session.SendTextAsync(ErrorFrame("ServerError", "closing"));
            await session.SendCloseAsync(1000, "");
            await session.HoldAsync(200);
        });
        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url, o => o.Reconnect = false));

        var yielded = new List<NewsdataResponse>();
        await foreach (var response in ws.StreamAsync("reg-1")) yielded.Add(response);

        Assert.Empty(yielded);
    }

    // ---- reconnect delay ------------------------------------------------------

    [Fact(Timeout = 30000)]
    public async Task The_reconnect_delay_resets_on_connect_but_grows_while_the_server_refuses()
    {
        var delays = new List<long>();
        var reconnecting = new Regex(@"reconnecting .* in (\d+)ms");
        using var client = new NewsDataApiClient(new NewsDataApiClientOptions
        {
            ApiKey = "key",
            Logger = (level, message) =>
            {
                var m = reconnecting.Match(message);
                if (m.Success) lock (delays) delays.Add(long.Parse(m.Groups[1].Value));
            },
        });
        using var server = new MockWebSocketServer(101, async (session, n) =>
        {
            if (n <= 3) // accept, refuse, close 1011
            {
                await session.SendTextAsync(ErrorFrame("ServerError", "temporarily unavailable"));
                await session.SendCloseAsync(1011, "ServerError");
            }
            else if (n == 4) // a healthy connection that drops
            {
                await session.SendCloseAsync(1011, "restart");
            }
            else
            {
                await session.SendTextAsync(ArticleFrame("a1", "finally"));
            }
            await session.HoldAsync(300);
        });
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url, o =>
        {
            o.ReconnectDelay = TimeSpan.FromMilliseconds(20);
            o.ReconnectDelayMax = TimeSpan.FromSeconds(5);
        }));

        await foreach (var response in ws.StreamAsync("reg-1"))
        {
            if (response.Status == "success") break;
        }

        // 20, 40, 80: refused connections keep backing off. 20: a connection
        // the server did not refuse resets the delay.
        Assert.Equal(new long[] { 20, 40, 80, 20 }, delays);
    }

    // ---- UTF-8 across read-buffer boundaries ---------------------------------

    [Fact(Timeout = 20000)]
    public async Task Non_English_text_in_frames_larger_than_the_read_buffer_is_not_corrupted()
    {
        // About 45 KB of mostly 3-byte UTF-8 characters: the 8 KiB read
        // boundaries fall inside characters.
        var title = string.Concat(Enumerable.Repeat("हिन्दी समाचार ", 1200));
        using var server = new MockWebSocketServer(101, async (session, n) =>
        {
            await session.SendTextAsync(ArticleFrame("a1", title));
            await session.HoldAsync(300);
        });
        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url, o => o.Reconnect = false));

        string? got = null;
        await foreach (var response in ws.StreamAsync("reg-1"))
        {
            got = response.Results[0].GetProperty("title").GetString();
            break;
        }

        Assert.NotNull(got);
        Assert.DoesNotContain('�', got!);
        Assert.Equal(title, got);
    }

    // ---- handshake failures ----------------------------------------------------

    [Fact(Timeout = 20000)]
    public async Task A_failed_handshake_reports_the_underlying_error_without_the_key()
    {
        int port;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop(); // nothing listens there now

        using var client = new NewsDataApiClient(new NewsDataApiClientOptions { ApiKey = "SECRET-KEY-123" });
        using var ws = new NewsDataApiWebSocket(client,
            Options($"ws://127.0.0.1:{port}/ws/event", o => o.Reconnect = false));

        var err = await Assert.ThrowsAsync<NewsdataWebSocketException>(async () =>
        {
            await foreach (var _ in ws.StreamAsync("reg-1")) { }
        });

        Assert.StartsWith("connection error: ", err.Message);
        Assert.DoesNotContain("SECRET-KEY-123", err.Message);
    }

    [Fact(Timeout = 20000)]
    public async Task The_handshake_status_is_read_from_the_response_not_from_the_message()
    {
        using var server = new MockWebSocketServer(503, (session, n) => Task.CompletedTask);
        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url, o => o.Reconnect = false));

        var err = await Assert.ThrowsAsync<NewsdataWebSocketException>(async () =>
        {
            await foreach (var _ in ws.StreamAsync("reg-1")) { }
        });

        Assert.IsNotType<NewsdataWebSocketAuthException>(err);
        Assert.Equal("handshake failed (HTTP 503)", err.Message);
    }

    // ---- receive timeout (opt-in) --------------------------------------------

    [Fact(Timeout = 30000)]
    public async Task With_a_receive_timeout_a_silent_connection_counts_as_dead()
    {
        using var server = new MockWebSocketServer(101, async (session, n) => await session.HoldAsync(10_000));
        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url, o =>
        {
            o.Reconnect = false;
            o.ReceiveTimeout = TimeSpan.FromMilliseconds(300);
        }));

        var watch = Stopwatch.StartNew();
        var err = await Assert.ThrowsAsync<NewsdataWebSocketException>(async () =>
        {
            await foreach (var _ in ws.StreamAsync("reg-1")) { }
        });

        Assert.IsNotType<NewsdataWebSocketAuthException>(err);
        Assert.True(watch.ElapsedMilliseconds < 3000, $"took {watch.ElapsedMilliseconds} ms");
    }

    [Fact(Timeout = 30000)]
    public async Task Without_a_receive_timeout_a_quiet_connection_keeps_streaming()
    {
        using var server = new MockWebSocketServer(101, async (session, n) =>
        {
            await session.HoldAsync(1500);
            await session.SendTextAsync(ArticleFrame("a1", "late news"));
            await session.HoldAsync(300);
        });
        using var client = PlainClient();
        using var ws = new NewsDataApiWebSocket(client, Options(server.Url, o => o.Reconnect = false));

        string? got = null;
        await foreach (var response in ws.StreamAsync("reg-1"))
        {
            got = response.GetArticlesV2()[0].Title;
            break;
        }

        Assert.Equal("late news", got);
        Assert.Equal(1, server.ConnectionCount);
    }

    // ---- registration: rawQuery and news_type --------------------------------

    [Fact]
    public async Task Register_with_rawQuery_sends_its_parameters_plus_news_type()
    {
        var handler = new MockHandler(_ => Resp(HttpStatusCode.OK,
            "{\"status\":\"success\",\"results\":{\"registration_id\":\"reg-9\"}}"));
        using var client = ClientWith(handler);

        await client.WebsocketRegisterAsync(Params.Of().With("rawQuery", "q=bitcoin&language=en"));

        var query = handler.Requests.Single().RequestUri!.Query;
        Assert.Contains("q=bitcoin", query);
        Assert.Contains("language=en", query);
        Assert.Contains("news_type=news", query);
    }

    [Fact]
    public async Task Register_rejects_a_caller_supplied_news_type()
    {
        var handler = new MockHandler(_ => Resp(HttpStatusCode.OK, "{\"status\":\"success\",\"results\":{}}"));
        using var client = ClientWith(handler);

        await Assert.ThrowsAsync<NewsdataValidationException>(() =>
            client.WebsocketRegisterAsync(Params.Of().With("q", "x").With("news_type", "market")));
        Assert.Empty(handler.Requests);
    }
}
