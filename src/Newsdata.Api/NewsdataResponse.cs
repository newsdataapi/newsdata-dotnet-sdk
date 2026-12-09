using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Newsdata.Api;

/// <summary>
/// Top-level envelope returned by every endpoint.
///
/// <para><see cref="Results"/> is held as a raw <see cref="JsonElement"/>
/// because its shape varies by endpoint:</para>
/// <list type="bullet">
///   <item>News endpoints (v2 news, market, crypto; v1 latest, archive, crypto, market) return an array of articles.</item>
///   <item>The v2 count endpoints return an array of per-interval counts, each with <c>date_time</c> and <c>count</c>, and the overall count in <see cref="TotalResults"/>.</item>
///   <item>The v1 count endpoints return one aggregate object when called without an <c>interval</c>, and an array of per-interval counts with one.</item>
/// </list>
/// Use <see cref="GetArticlesV2"/> / <see cref="GetArticles"/> /
/// <see cref="GetAggregate"/> to decode it. <c>GetArticlesV2</c> decodes the
/// v2 article layout (the v2 endpoints and the real-time stream),
/// <c>GetArticles</c> the v1 one.
/// </summary>
public sealed class NewsdataResponse
{
    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("totalResults")]
    public int TotalResults { get; init; }

    [JsonPropertyName("results")]
    public JsonElement Results { get; init; }

    [JsonPropertyName("nextPage")]
    public string? NextPage { get; init; }

    /// <summary>HTTP response headers, when <c>IncludeHeaders=true</c> was set on the client.</summary>
    [JsonIgnore]
    public HttpResponseHeaders? Headers { get; init; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
    };

    /// <summary>
    /// Decode <see cref="Results"/> as a list of v1 articles — the layout of
    /// the v1 endpoints. Returns an empty list when <c>Results</c> is empty or
    /// not a JSON array.
    ///
    /// <para>Use <see cref="GetArticlesV2"/> instead for the v2 endpoints and
    /// the real-time stream, whose articles spell the same data differently
    /// (<c>url</c>, <c>published_at</c>, <c>id</c>).</para>
    /// </summary>
    /// <exception cref="Exceptions.NewsdataException">The articles cannot be
    /// decoded; the <see cref="JsonException"/> is the inner exception.</exception>
    public IReadOnlyList<Article> GetArticles()
    {
        if (Results.ValueKind != JsonValueKind.Array)
            return Array.Empty<Article>();
        return Decode<Article>();
    }

    /// <summary>
    /// Decode <see cref="Results"/> as a list of v2 articles — the layout of
    /// the v2 endpoints and of the real-time stream. Returns an empty list
    /// when <c>Results</c> is empty or not a JSON array.
    ///
    /// <para>Use <see cref="GetArticles"/> instead for the v1 endpoints,
    /// whose articles spell the same data differently (<c>link</c>,
    /// <c>pubDate</c>, <c>article_id</c>).</para>
    /// </summary>
    /// <exception cref="Exceptions.NewsdataException">The articles cannot be
    /// decoded; the <see cref="JsonException"/> is the inner exception.</exception>
    public IReadOnlyList<ArticleV2> GetArticlesV2()
    {
        if (Results.ValueKind != JsonValueKind.Array)
            return Array.Empty<ArticleV2>();
        return Decode<ArticleV2>();
    }

    private List<T> Decode<T>()
    {
        try
        {
            return Results.Deserialize<List<T>>(JsonOptions) ?? new List<T>();
        }
        catch (JsonException e)
        {
            throw new Exceptions.NewsdataException($"could not decode the articles: {e.Message}", e);
        }
    }

    /// <summary>
    /// Decode <see cref="Results"/> as a map — the shape the v1 count endpoints
    /// return without an <c>interval</c>. Returns <c>null</c> when
    /// <c>Results</c> is not an object, as on every v2 count response; read
    /// those through <see cref="TotalResults"/> and <see cref="Results"/>.
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement>? GetAggregate()
    {
        if (Results.ValueKind != JsonValueKind.Object)
            return null;
        var dict = new Dictionary<string, JsonElement>();
        foreach (var prop in Results.EnumerateObject())
            dict[prop.Name] = prop.Value.Clone();
        return dict;
    }
}
