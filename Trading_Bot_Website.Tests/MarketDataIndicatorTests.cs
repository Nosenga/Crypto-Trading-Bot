using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TradingBot.Core.Interfaces;
using TradingBot.Data;
using TradingBot.Models;
using TradingBot.Services;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class MarketDataIndicatorTests
{
    [Fact]
    public async Task Calculate_indicators_computes_14_period_atr()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var data = Enumerable.Range(0, 15)
            .Select(index =>
            {
                var close = 100m + index;
                return new MarketData
                {
                    Symbol = "BTCUSDT",
                    Open = close,
                    High = close + (index == 14 ? 5m : 2m),
                    Low = close - 2m,
                    Close = close,
                    Volume = 1m,
                    Timestamp = DateTime.UtcNow.AddMinutes(index),
                    CloseTime = DateTime.UtcNow.AddMinutes(index + 1)
                };
            })
            .ToList();
        var service = new MarketDataService(
            context,
            NullLogger<MarketDataService>.Instance,
            new TestPriceFeed());

        var calculated = await service.CalculateIndicatorsAsync(data);

        Assert.Null(calculated[12].ATR);
        Assert.Equal(4m, calculated[13].ATR);
        Assert.Equal(4.21428571m, calculated[14].ATR);
    }

    [Fact]
    public async Task Calculate_indicators_populates_macd_signal_line_after_nine_values()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var now = DateTime.UtcNow;
        var data = Enumerable.Range(0, 50)
            .Select(index =>
            {
                var close = 100m + index;
                return new MarketData
                {
                    Symbol = "BTCUSDT",
                    Open = close,
                    High = close + 1m,
                    Low = close - 1m,
                    Close = close,
                    Volume = 1m,
                    Timestamp = now.AddMinutes(index),
                    CloseTime = now.AddMinutes(index + 1)
                };
            })
            .ToList();
        var service = new MarketDataService(
            context,
            NullLogger<MarketDataService>.Instance,
            new TestPriceFeed());

        var calculated = await service.CalculateIndicatorsAsync(data);

        Assert.Null(calculated[32].MACDSignal);
        Assert.NotNull(calculated[33].MACDSignal);
    }

    private sealed class TestPriceFeed : IPriceFeed
    {
        public Task<decimal> GetCurrentPriceAsync(string symbol) =>
            Task.FromResult(0m);

        public Task<Dictionary<string, decimal>> GetTickersAsync(
            IEnumerable<string> symbols) =>
            Task.FromResult(new Dictionary<string, decimal>());

        public Task<List<MarketData>> GetHistoricalCandlesAsync(
            string symbol, DateTime from, DateTime to, string timeframe = "1h") =>
            Task.FromResult(new List<MarketData>());

        public Task<Dictionary<string, (decimal StepSize, decimal MinNotional, decimal TickSize)>>
            GetExchangeFiltersAsync(IEnumerable<string> symbols) =>
            Task.FromResult(
                new Dictionary<string, (decimal, decimal, decimal)>());
    }
}
