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
