using System.Text.Json;
using Newsdata.Api;
using Newsdata.Api.Exceptions;
using Xunit;

namespace Newsdata.Api.Tests;

/// <summary>
/// Decoding v1 articles. On plans without the AI add-ons the API sends a
/// plain notice string in place of <c>ai_tag</c>, <c>ai_region</c>,
/// <c>ai_org</c> (normally lists) and <c>sentiment_stats</c> (normally an
/// object); the model must accept both shapes and never drop the page.
/// </summary>
public class ArticleTests
{
    private const string Notice = "ONLY AVAILABLE IN PROFESSIONAL AND CORPORATE PLANS";

    private static NewsdataResponse Response(string resultsJson)
    {
        using var doc = JsonDocument.Parse(resultsJson);
        return new NewsdataResponse { Status = "success", Results = doc.RootElement.Clone() };
    }

    [Fact]
    public void Plan_gated_fields_sent_as_strings_still_decode_every_article()
    {
        string Gated(string id) => "{\"article_id\":\"" + id + "\",\"title\":\"t\","
            + $"\"ai_tag\":\"{Notice}\",\"ai_region\":\"{Notice}\",\"ai_org\":\"{Notice}\","
            + $"\"sentiment_stats\":\"{Notice}\"}}";
        var resp = Response($"[{Gated("a1")},{Gated("a2")}]");

        var articles = resp.GetArticles();

        Assert.Equal(2, articles.Count);
        Assert.Equal(new[] { Notice }, articles[0].AiTag);
        Assert.Equal(new[] { Notice }, articles[0].AiRegion);
        Assert.Equal(new[] { Notice }, articles[0].AiOrg);
        Assert.Equal(JsonValueKind.String, articles[0].SentimentStats!.Value.ValueKind);
    }

    [Fact]
    public void Other_list_fields_accept_a_plain_string_too()
    {
        var resp = Response("[{\"article_id\":\"a1\",\"keywords\":\"election\",\"creator\":\"Jane Doe\","
            + "\"country\":\"india\",\"category\":\"politics\",\"symbol\":\"AAPL\",\"market_id\":\"m1\"}]");

        var article = resp.GetArticles()[0];

        Assert.Equal(new[] { "election" }, article.Keywords);
        Assert.Equal(new[] { "Jane Doe" }, article.Creator);
        Assert.Equal(new[] { "india" }, article.Country);
        Assert.Equal(new[] { "politics" }, article.Category);
        Assert.Equal(new[] { "AAPL" }, article.Symbol);
        Assert.Equal(new[] { "m1" }, article.MarketId);
    }

    [Fact]
    public void Fetched_at_summary_duplicate_and_coin_are_kept()
    {
        var resp = Response("[{\"article_id\":\"a1\",\"fetched_at\":\"2026-11-29 10:15:00\","
            + "\"ai_summary\":\"A short summary.\",\"duplicate\":true,\"coin\":[\"btc\",\"eth\"]}]");

        var article = resp.GetArticles()[0];

        Assert.Equal("2026-11-29 10:15:00", article.FetchedAt);
        Assert.Equal("A short summary.", article.AiSummary);
        Assert.True(article.Duplicate);
        Assert.Equal(new[] { "btc", "eth" }, article.Coin);
    }

    [Fact]
    public void The_added_fields_follow_the_rules_of_the_others()
    {
        var articles = Response("[{\"article_id\":\"a1\"},"
            + "{\"article_id\":\"a2\",\"duplicate\":false,\"coin\":\"btc\"}]").GetArticles();

        Assert.Null(articles[0].FetchedAt);
        Assert.Null(articles[0].AiSummary);
        Assert.Null(articles[0].Duplicate);
        Assert.Null(articles[0].Coin);
        Assert.False(articles[1].Duplicate);
        Assert.Equal(new[] { "btc" }, articles[1].Coin);
    }

    [Fact]
    public void The_earlier_positional_constructor_still_builds_an_article()
    {
        var article = new Article("a1", "title", null, null, null, null, null, null, null, null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null,
            null, null, null);

        Assert.Equal("a1", article.ArticleId);
        Assert.Equal("title", article.Title);
        Assert.Null(article.FetchedAt);
        Assert.Null(article.AiSummary);
        Assert.Null(article.Duplicate);
        Assert.Null(article.Coin);
    }

    [Fact]
    public void Absent_and_null_list_fields_stay_null()
    {
        var article = Response("[{\"article_id\":\"a1\",\"keywords\":null}]").GetArticles()[0];

        Assert.Null(article.Keywords);
        Assert.Null(article.AiTag);
    }

    [Fact]
    public void A_decode_failure_throws_a_NewsdataException_with_the_cause()
    {
        var resp = Response("[{\"article_id\":\"a1\",\"source_priority\":\"not a number\"}]");

        var err = Assert.Throws<NewsdataException>(() => resp.GetArticles());
        Assert.IsType<JsonException>(err.InnerException);
    }

    [Fact]
    public void A_version_2_decode_failure_throws_a_NewsdataException_too()
    {
        var resp = Response("[{\"id\":\"a1\",\"media\":12345}]");

        Assert.Throws<NewsdataException>(() => resp.GetArticlesV2());
    }
}
