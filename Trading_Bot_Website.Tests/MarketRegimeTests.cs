using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TradingBot.Core.Interfaces;
using TradingBot.Data;
using TradingBot.Models;
using TradingBot.Services;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class MarketRegimeTests
{
    [Theory]
    [InlineData(25, "Trending")]
    [InlineData(24.99, "Choppy")]
    [InlineData(20, "Choppy")]
    [InlineData(19.99, "Ranging")]
    public async Task Get_market_regime_uses_latest_closed_candle(
        double adx, string expectedRegime)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var now = DateTime.UtcNow;
        context.MarketData.AddRange(
            new MarketData
            {
                Symbol = "BTCUSDT",
                Timeframe = "15m",
                Timestamp = now.AddMinutes(-15),
                CloseTime = now,
                IsClosed = true,
                ADX = (decimal)adx
            },
            new MarketData
            {
                Symbol = "BTCUSDT",
                Timeframe = "15m",
                Timestamp = now,
                CloseTime = now.AddMinutes(15),
                IsClosed = false,
                ADX = 80m
            });
        await context.SaveChangesAsync();

        var service = new SignalService(
            context,
            new TestMarketDataService(),
            new TestNewsService(),
            NullLogger<SignalService>.Instance,
            new ConfigurationBuilder().Build());

        var regime = await service.GetMarketRegimeAsync("BTCUSDT");

        Assert.Equal(expectedRegime, regime);
    }

    private sealed class TestMarketDataService : IMarketDataService
    {
        public Task<List<MarketData>> GetHistoricalDataAsync(
            string symbol, DateTime from, DateTime to) =>
            Task.FromResult(new List<MarketData>());

        public Task<MarketData?> GetLatestPriceAsync(string symbol) =>
            Task.FromResult<MarketData?>(null);

        public Task<Dictionary<string, decimal>> GetPriceUpdatesAsync(
            List<string> symbols) =>
            Task.FromResult(new Dictionary<string, decimal>());

        public Task<List<MarketData>> CalculateIndicatorsAsync(
            List<MarketData> data) =>
            Task.FromResult(data);

        public Task RefreshRecentCandlesAsync(
            string symbol, string timeframe = "1m", int limit = 100) =>
            Task.CompletedTask;
    }

    private sealed class TestNewsService : INewsService
    {
        public Task<double> GetCurrentMarketSentimentAsync() =>
            Task.FromResult(0d);
    }
}
