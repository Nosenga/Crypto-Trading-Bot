using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TradingBot.Data;
using TradingBot.Services;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class NewsServiceTests
{
    [Fact]
    public async Task Whole_word_matching_does_not_match_sec_inside_second()
    {
        Assert.Equal(0.2, await ScoreHeadlineAsync("Second rally reported"));
        Assert.Equal(-0.2, await ScoreHeadlineAsync("SEC-related report"));
    }

    [Fact]
    public async Task Whole_word_matching_does_not_match_ban_inside_bank()
    {
        Assert.Equal(0.2, await ScoreHeadlineAsync("Bank rally reported"));
        Assert.Equal(0.2, await ScoreHeadlineAsync("Bank's rally reported"));
        Assert.Equal(0.2, await ScoreHeadlineAsync("Banks rally reported"));
    }

    [Fact]
    public async Task Headline_with_sec_bans_matches_both_bearish_words()
    {
        Assert.Equal(-0.4, await ScoreHeadlineAsync("SEC bans crypto"));
    }

    [Fact]
    public void News_request_has_timeout_of_10_seconds_or_less()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection).Options;
        using var context = new AppDbContext(options);
        var factory = new TestHttpClientFactory("<rss><channel /></rss>");
        _ = new NewsService(context, NullLogger<NewsService>.Instance, factory);
        Assert.InRange(factory.Client.Timeout, TimeSpan.FromMilliseconds(1),
            TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task News_scoring_uses_whole_words_and_sets_http_timeout()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        const string rss =
            """
            <rss><channel>
              <item><title>Second rally reported</title><pubDate>Wed, 03 Dec 2026 10:00:00 GMT</pubDate></item>
              <item><title>SEC lawsuit announced</title><pubDate>Wed, 03 Dec 2026 10:00:00 GMT</pubDate></item>
            </channel></rss>
            """;
        var clientFactory = new TestHttpClientFactory(rss);
        var service = new NewsService(
            context, NullLogger<NewsService>.Instance, clientFactory);

        await service.FetchAndScoreNewsAsync();

        var scoredArticles = await context.NewsSentiments
            .OrderBy(article => article.Headline)
            .ToListAsync();
        Assert.Equal(2, scoredArticles.Count);
        Assert.Equal(-0.4, scoredArticles[0].Score);
        Assert.Equal(0.2, scoredArticles[1].Score);
        Assert.Equal(TimeSpan.FromSeconds(10), clientFactory.Client.Timeout);
    }

    private static async Task<double> ScoreHeadlineAsync(string headline)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        const string pubDate = "Wed, 03 Dec 2026 10:00:00 GMT";
        var rss = $"<rss><channel><item><title>{headline}</title><pubDate>{pubDate}</pubDate></item></channel></rss>";
        var factory = new TestHttpClientFactory(rss);
        var service = new NewsService(
            context, NullLogger<NewsService>.Instance, factory);
        await service.FetchAndScoreNewsAsync();
        return (await context.NewsSentiments.SingleAsync()).Score;
    }

    private sealed class TestHttpClientFactory(string responseBody)
        : IHttpClientFactory
    {
        public HttpClient Client { get; } = new(
            new StaticResponseHandler(responseBody));

        public HttpClient CreateClient(string name) => Client;
    }

    private sealed class StaticResponseHandler(string responseBody)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody)
            });
    }
}
