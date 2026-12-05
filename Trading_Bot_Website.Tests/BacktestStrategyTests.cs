using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TradingBot.Core.Interfaces;
using TradingBot.Data;
using TradingBot.Models;
using TradingBot.Services;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class BacktestStrategyTests
{
    [Theory]
    [InlineData(1000, false)]
    [InlineData(1001, true)]
    public async Task Insufficient_data_rejects_ranges_over_1000_hours(
        int rangeHours, bool shouldThrow)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var strategy = new Strategy
        {
            Name = "Backtest strategy",
            Type = StrategyType.RSI,
            Symbol = "BTCUSDT"
        };
        context.Strategies.Add(strategy);
        await context.SaveChangesAsync();

        var priceFeed = new TestPriceFeed();
        var service = new BacktestService(
            context,
            priceFeed,
            new TestMarketDataService(new List<MarketData>()),
            NullLogger<BacktestService>.Instance);
        var startDate = DateTime.UtcNow.AddDays(-50);
        var endDate = startDate.AddHours(rangeHours);

        if (shouldThrow)
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.RunBacktestAsync(
                    strategy.Id, startDate, endDate));

            Assert.Equal(
                "Date range too large. Please select a range under 40 days.",
                exception.Message);
            Assert.False(priceFeed.HistoricalFetchCalled);
        }
        else
        {
            await service.RunBacktestAsync(strategy.Id, startDate, endDate);
            Assert.True(priceFeed.HistoricalFetchCalled);
        }
    }

    [Theory]
    [InlineData(StrategyType.RSI, true, false)]
    [InlineData(StrategyType.RSI, false, true)]
    [InlineData(StrategyType.BollingerBands, true, false)]
    [InlineData(StrategyType.BollingerBands, false, true)]
    [InlineData(StrategyType.BollingerReversion, true, false)]
    [InlineData(StrategyType.BollingerReversion, false, true)]
    public async Task Buy_signals_respect_sma50_trend_filter(
        StrategyType strategyType, bool belowSma50, bool expectedBuy)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var strategy = new Strategy
        {
            Name = "Backtest strategy",
            Type = strategyType,
            Symbol = "BTCUSDT"
        };
        context.Strategies.Add(strategy);
        await context.SaveChangesAsync();

        var candles = Enumerable.Range(0, 51)
            .Select(index => new MarketData
            {
                Symbol = "BTCUSDT",
                Timeframe = "1h",
                Open = 100m,
                High = 101m,
                Low = 99m,
                Close = 100m,
                Volume = 1m,
                Timestamp = DateTime.UtcNow.AddHours(index),
                CloseTime = DateTime.UtcNow.AddHours(index + 1),
                IsClosed = true
            })
            .ToList();
        candles[^1].SMA50 = belowSma50 ? 101m : 100m;
        candles[^1].RSI = 20m;
        candles[^1].BollingerLower = 100m;
        candles[^1].BollingerUpper = 110m;
        candles[^1].SMA20 = 105m;

        var service = new BacktestService(
            context,
            new TestPriceFeed(),
            new TestMarketDataService(candles),
            NullLogger<BacktestService>.Instance);

        var result = await service.RunBacktestAsync(
            strategy.Id, DateTime.UtcNow.AddDays(-3), DateTime.UtcNow);

        using var tradeLog = JsonDocument.Parse(result.TradeLogJson!);
        var hasBuy = tradeLog.RootElement
            .EnumerateArray()
            .Any(trade => trade.GetProperty("Type").GetString() == "BUY");

        Assert.Equal(expectedBuy, hasBuy);
    }

    private sealed class TestMarketDataService(List<MarketData> candles)
        : IMarketDataService
    {
        public Task<List<MarketData>> GetHistoricalDataAsync(
            string symbol, DateTime from, DateTime to) =>
            Task.FromResult(candles);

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

    private sealed class TestPriceFeed : IPriceFeed
    {
        public bool HistoricalFetchCalled { get; private set; }

        public Task<decimal> GetCurrentPriceAsync(string symbol) =>
            Task.FromResult(0m);

        public Task<Dictionary<string, decimal>> GetTickersAsync(
            IEnumerable<string> symbols) =>
            Task.FromResult(new Dictionary<string, decimal>());

        public Task<List<MarketData>> GetHistoricalCandlesAsync(
            string symbol, DateTime from, DateTime to, string timeframe = "1h") =>
            FetchHistoricalCandlesAsync();

        public Task<Dictionary<string, (decimal StepSize, decimal MinNotional, decimal TickSize)>>
            GetExchangeFiltersAsync(IEnumerable<string> symbols) =>
            Task.FromResult(
                new Dictionary<string, (decimal, decimal, decimal)>());

        private Task<List<MarketData>> FetchHistoricalCandlesAsync()
        {
            HistoricalFetchCalled = true;
            return Task.FromResult(new List<MarketData>());
        }
    }
}
