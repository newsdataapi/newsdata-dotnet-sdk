using System.Text.Json.Serialization;

namespace Newsdata.Api;

/// <summary>
/// A single news article returned by API v1 of the Newsdata.io API.
///
/// <para>v2 renamed and regrouped these fields; see
/// <see cref="ArticleV2"/>.</para>
///
/// <para>Record type — immutable; access fields via property syntax.
/// JSON keys use the API's snake_case; property names are PascalCase.</para>
///
/// <para>The API sends a plain notice string in place of a field the plan does
/// not include: <c>ai_region</c> and <c>ai_org</c> outside the Corporate plan,
/// <c>ai_summary</c> and <c>content</c> on plans without them. A list field
/// then holds that one notice (<see cref="ArticleV2.IsPlanNotice"/> recognises
/// it). A field the API does not send is <c>null</c>.</para>
///
/// <para>The crypto endpoint fills <c>Coin</c>; the market endpoint fills
/// <c>Symbol</c> and <c>MarketId</c>. The last four parameters are optional,
/// so code written before they were added still compiles.</para>
/// </summary>
public sealed record Article(
    [property: JsonPropertyName("article_id")]    string ArticleId,
    [property: JsonPropertyName("title")]         string? Title,
    [property: JsonPropertyName("link")]          string? Link,
    [property: JsonPropertyName("description")]   string? Description,
    [property: JsonPropertyName("content")]       string? Content,
    [property: JsonPropertyName("keywords"), JsonConverter(typeof(StringListConverter))]      IReadOnlyList<string>? Keywords,
    [property: JsonPropertyName("creator"), JsonConverter(typeof(StringListConverter))]       IReadOnlyList<string>? Creator,
    [property: JsonPropertyName("video_url")]     string? VideoUrl,
    [property: JsonPropertyName("image_url")]     string? ImageUrl,
    [property: JsonPropertyName("pubDate")]       string? PubDate,
    [property: JsonPropertyName("pubDateTZ")]     string? PubDateTZ,
    [property: JsonPropertyName("source_id")]     string? SourceId,
    [property: JsonPropertyName("source_priority")] int? SourcePriority,
    [property: JsonPropertyName("source_url")]    string? SourceUrl,
    [property: JsonPropertyName("source_icon")]   string? SourceIcon,
    [property: JsonPropertyName("source_name")]   string? SourceName,
    [property: JsonPropertyName("language")]      string? Language,
    [property: JsonPropertyName("country"), JsonConverter(typeof(StringListConverter))]       IReadOnlyList<string>? Country,
    [property: JsonPropertyName("category"), JsonConverter(typeof(StringListConverter))]      IReadOnlyList<string>? Category,
    [property: JsonPropertyName("ai_tag"), JsonConverter(typeof(StringListConverter))]        IReadOnlyList<string>? AiTag,
    [property: JsonPropertyName("ai_region"), JsonConverter(typeof(StringListConverter))]     IReadOnlyList<string>? AiRegion,
    [property: JsonPropertyName("ai_org"), JsonConverter(typeof(StringListConverter))]        IReadOnlyList<string>? AiOrg,
    [property: JsonPropertyName("sentiment")]     string? Sentiment,
    [property: JsonPropertyName("sentiment_stats")] System.Text.Json.JsonElement? SentimentStats,
    [property: JsonPropertyName("datatype")]      string? DataType,
    [property: JsonPropertyName("symbol"), JsonConverter(typeof(StringListConverter))]        IReadOnlyList<string>? Symbol,
    [property: JsonPropertyName("market_id"), JsonConverter(typeof(StringListConverter))]     IReadOnlyList<string>? MarketId,
    [property: JsonPropertyName("fetched_at")]    string? FetchedAt = null,
    [property: JsonPropertyName("ai_summary")]    string? AiSummary = null,
    [property: JsonPropertyName("duplicate")]     bool? Duplicate = null,
    [property: JsonPropertyName("coin"), JsonConverter(typeof(StringListConverter))]          IReadOnlyList<string>? Coin = null);
