namespace Newsdata.Api;

/// <summary>
/// Endpoint identifiers for the <see cref="NewsDataApiClient"/> pagination
/// helpers. Only the news and count identifiers page:
/// <see cref="NewsDataApiClient.ScrollAllAsync"/> and
/// <see cref="NewsDataApiClient.Paginate"/> reject the sources and real-time
/// query identifiers before sending a request.
/// </summary>
public static class Endpoint
{
    /// <summary><c>/1/latest</c> — latest news.</summary>
    public const string Latest = "latest";

    /// <summary><c>/1/archive</c> — historical news.</summary>
    public const string Archive = "archive";

    /// <summary><c>/1/crypto</c> — cryptocurrency news.</summary>
    public const string Crypto = "crypto";

    /// <summary><c>/1/sources</c> — available news sources (single page).</summary>
    public const string Sources = "sources";

    /// <summary><c>/1/market</c> — market / financial news.</summary>
    public const string Market = "market";

    /// <summary>
    /// <c>/1/count</c> — article counts: one total, or one per time
    /// interval when <c>interval</c> is set (requires
    /// <c>from_date</c>/<c>to_date</c>).
    /// </summary>
    public const string Count = "count";

    /// <summary>
    /// <c>/1/crypto/count</c> — crypto article counts: one total, or one per time
    /// interval when <c>interval</c> is set (requires
    /// <c>from_date</c>/<c>to_date</c>).
    /// </summary>
    public const string CryptoCount = "crypto_count";

    /// <summary>
    /// <c>/1/market/count</c> — market article counts: one total, or one per time
    /// interval when <c>interval</c> is set (requires
    /// <c>from_date</c>/<c>to_date</c>).
    /// </summary>
    public const string MarketCount = "market_count";


    /// <summary><c>/2/news</c> — latest news, or historical with dates.</summary>
    public const string NewsV2 = "news_v2";

    /// <summary><c>/2/market</c> — market / financial news.</summary>
    public const string MarketV2 = "market_v2";

    /// <summary><c>/2/crypto</c> — cryptocurrency news.</summary>
    public const string CryptoV2 = "crypto_v2";

    /// <summary><c>/2/sources</c> — available news sources (single page).</summary>
    public const string SourcesV2 = "sources_v2";

    /// <summary><c>/2/count/news</c> — news article counts per time interval.</summary>
    public const string CountNewsV2 = "count_news_v2";

    /// <summary><c>/2/count/market</c> — market article counts per time interval.</summary>
    public const string CountMarketV2 = "count_market_v2";

    /// <summary><c>/2/count/crypto</c> — crypto article counts per time interval.</summary>
    public const string CountCryptoV2 = "count_crypto_v2";

    /// <summary>
    /// <c>/2/websocket/register</c> — register a real-time news query.
    /// Deprecated: use <see cref="WebsocketRegisterNews"/> instead. This
    /// identifier will be removed in a future release.
    /// </summary>
    [Obsolete("Endpoint.WebsocketRegister is deprecated and will be removed in a future release; use Endpoint.WebsocketRegisterNews instead.")]
    public const string WebsocketRegister = "websocket_register";

    /// <summary><c>/2/websocket/register/news</c> — register a real-time news query.</summary>
    public const string WebsocketRegisterNews = "websocket_register_news";

    /// <summary>
    /// <c>/2/websocket/register/market</c> — register a real-time
    /// financial-market query.
    /// </summary>
    public const string WebsocketRegisterMarket = "websocket_register_market";

    /// <summary><c>/2/websocket/fetch</c> — list registered real-time queries.</summary>
    public const string WebsocketFetch = "websocket_fetch";

    /// <summary><c>/2/websocket/delete</c> — delete a registered real-time query.</summary>
    public const string WebsocketDelete = "websocket_delete";
}
