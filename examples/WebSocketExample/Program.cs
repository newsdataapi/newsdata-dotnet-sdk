// Real-time news streaming.
//
//   NEWSDATA_API_KEY=<your key> dotnet run --project examples/WebSocketExample
//
// Articles are matched by a registered query. If NEWSDATA_REGISTRATION_ID is
// set, that query is streamed directly; otherwise the example registers a demo
// query first and prints the resulting registration_id so you can reuse it on
// the next run. The demo query is a news query (q="pizza"); set
// NEWSDATA_WS_TYPE=market for a financial-market query instead (market_id
// aapl-us-vy and msft-us-vy, which needs market access on your plan). Market
// articles also carry the tickers they mention.
//
// The registration is not deleted when the example stops, so the next run can
// stream it again. Remove it when you no longer need it:
//
//   await ws.WebsocketDeleteAsync(registrationId);
using System.Runtime.InteropServices;
using System.Text.Json;
using Newsdata.Api;
using Newsdata.Api.Exceptions;

var apiKey = Environment.GetEnvironmentVariable("NEWSDATA_API_KEY");
if (string.IsNullOrEmpty(apiKey))
{
    Console.Error.WriteLine("Set NEWSDATA_API_KEY in your environment before running this example.");
    return 1;
}

// Apple and Microsoft listings, followed by the market demo query.
string[] demoMarketIds = { "aapl-us-vy", "msft-us-vy" };

// Stop cleanly on Ctrl-C, and on SIGTERM (for example `docker stop`).
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true; // keep the process alive so the stream can close
    cts.Cancel();
};
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
{
    ctx.Cancel = true;
    cts.Cancel();
});

using var client = new NewsDataApiClient(new NewsDataApiClientOptions { ApiKey = apiKey });
using var ws = new NewsDataApiWebSocket(client);

try
{
    var registrationId = Environment.GetEnvironmentVariable("NEWSDATA_REGISTRATION_ID");
    if (string.IsNullOrEmpty(registrationId))
        registrationId = await RegisterDemoQuery(ws, demoMarketIds, cts.Token);

    Console.WriteLine($"streaming {registrationId} — Ctrl-C to stop");

    await foreach (var response in ws.StreamAsync(registrationId, cts.Token))
    {
        // The real-time feed is API v2, whose articles carry `url` and
        // `published_at` and group the source, media and AI fields.
        foreach (var article in response.GetArticlesV2())
        {
            // market articles also list the tickers they mention
            var tickers = article.Ticker is { Count: > 0 } t ? $"[{string.Join(", ", t)}] " : "";
            Console.WriteLine($"{tickers}{article.Title} - {article.Url}");
        }
    }
}
catch (Exception e) when (cts.IsCancellationRequested
                           && (e is OperationCanceledException || e is NewsdataNetworkException))
{
    // Ctrl-C arrived during a request ("request cancelled"); nothing more to do.
}
catch (NewsdataWebSocketAuthException e)
{
    // A refusal is never yielded as news: the server's explanation arrives
    // here, with its code (Unauthorized, ApiLimitExceeded,
    // DeviceLimitExceeded, …), also when a market query's plan has no market
    // access.
    Console.Error.WriteLine($"rejected ({e.ErrorCode}): {e.Message}");
    return 1;
}
catch (NewsdataException e)
{
    Console.Error.WriteLine($"error: {e.Message}");
    return 1;
}

Console.WriteLine("stopped");
return 0;

// Register the demo query — a market query when NEWSDATA_WS_TYPE=market,
// otherwise q="pizza" — and return its registration_id. Registering an
// identical query again answers HTTP 409 with the existing id in the response
// body: reuse it instead of failing.
static async Task<string> RegisterDemoQuery(NewsDataApiWebSocket ws, string[] marketIds, CancellationToken ct)
{
    string query;
    NewsdataResponse response;
    try
    {
        if (Environment.GetEnvironmentVariable("NEWSDATA_WS_TYPE") == "market")
        {
            query = "market_id=" + string.Join(",", marketIds);
            response = await ws.WebsocketRegisterMarketAsync(Params.Of().With("market_id", marketIds), ct);
        }
        else
        {
            query = "q=\"pizza\"";
            response = await ws.WebsocketRegisterNewsAsync(Params.Of().With("q", "pizza"), ct);
        }
    }
    catch (NewsdataApiException e) when (e.StatusCode == 409 && RegistrationIdFrom(e.ResponseBody) is { Length: > 0 } existing)
    {
        Console.WriteLine($"query already registered; reusing {existing}");
        return existing;
    }

    var id = response.Results.ValueKind == JsonValueKind.Object
             && response.Results.TryGetProperty("registration_id", out var value)
             && value.ValueKind == JsonValueKind.String
        ? value.GetString()
        : null;
    if (string.IsNullOrEmpty(id))
        throw new NewsdataException("the register response carries no registration_id");
    Console.WriteLine($"registered demo query {query} -> {id}");
    return id;
}

// The results.registration_id of a 409 response body, or null.
static string? RegistrationIdFrom(string? body)
{
    if (string.IsNullOrEmpty(body)) return null;
    try
    {
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.ValueKind == JsonValueKind.Object
               && doc.RootElement.TryGetProperty("results", out var results)
               && results.ValueKind == JsonValueKind.Object
               && results.TryGetProperty("registration_id", out var id)
               && id.ValueKind == JsonValueKind.String
            ? id.GetString()
            : null;
    }
    catch (JsonException)
    {
        return null;
    }
}
