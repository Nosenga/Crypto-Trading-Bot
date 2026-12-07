using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TradingBot.Data;
using TradingBot.Models;
using TradingBot.Services;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class NewsVetoDefaultTests
{
    [Fact]
    public async Task News_veto_defaults_to_log_only_when_key_is_missing()
    {
        var (signals, stored) = await GenerateBuySignalAsync(null);
        Assert.Contains(signals, IsBuy);
        Assert.Contains(stored, IsBuy);
    }

    [Fact]
    public async Task Log_only_mode_does_not_block_buy_signal()
    {
        var (signals, stored) = await GenerateBuySignalAsync(false);
        Assert.Contains(signals, IsBuy);
        Assert.Contains(stored, IsBuy);
    }

    private static bool IsBuy(Signal signal) =>
        signal.Type is SignalType.Buy or SignalType.StrongBuy;

    private static async Task<(List<Signal> Generated, List<Signal> Stored)>
        GenerateBuySignalAsync(bool? enforceVeto)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();

        var start = DateTime.UtcNow.AddMinutes(-50 * 15);
        for (var index = 0; index < 50; index++)
        {
            var timestamp = start.AddMinutes(index * 15);
            context.MarketData.Add(new MarketData
            {
                Symbol = "BTCUSDT", Timeframe = "15m", IsClosed = true,
                Timestamp = timestamp, CloseTime = timestamp.AddMinutes(15),
                Open = 100m, High = 101m, Low = 99m, Close = 100m,
                Volume = 100m, SMA50 = 100m, SMA20 = 100m,
                RSI = index == 49 ? 20m : 60m
            });
        }
        var macroTimestamp = DateTime.UtcNow.AddHours(-1);
        context.MarketData.Add(new MarketData
        {
            Symbol = "BTCUSDT", Timeframe = "1h", IsClosed = true,
            Timestamp = macroTimestamp, CloseTime = macroTimestamp.AddHours(1),
            Open = 101m, High = 102m, Low = 99m, Close = 101m,
            Volume = 100m, SMA50 = 100m, ADX = 19m
        });
        await context.SaveChangesAsync();

        var settings = new Dictionary<string, string?>
        {
            ["TradingBot:AllowedSymbols:0"] = "BTCUSDT"
        };
        if (enforceVeto.HasValue)
            settings["TradingBot:News:EnforceVeto"] = enforceVeto.Value.ToString();
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var service = new SignalService(
            context, new EmptyMarketDataService(), new BearishNewsService(),
            NullLogger<SignalService>.Instance, config);

        var generated = await service.GenerateSignalsAsync("BTCUSDT");
        return (generated, await context.Signals.ToListAsync());
    }

    private sealed class BearishNewsService : INewsService
    {
        public Task<double> GetCurrentMarketSentimentAsync() => Task.FromResult(-0.5d);
        public Task FetchAndScoreNewsAsync() => Task.CompletedTask;
    }

    private sealed class EmptyMarketDataService : IMarketDataService
    {
        public Task<List<MarketData>> GetHistoricalDataAsync(string symbol, DateTime from, DateTime to) => Task.FromResult(new List<MarketData>());
        public Task<MarketData?> GetLatestPriceAsync(string symbol) => Task.FromResult<MarketData?>(null);
        public Task<Dictionary<string, decimal>> GetPriceUpdatesAsync(List<string> symbols) => Task.FromResult(new Dictionary<string, decimal>());
        public Task<List<MarketData>> CalculateIndicatorsAsync(List<MarketData> data) => Task.FromResult(data);
        public Task RefreshRecentCandlesAsync(string symbol, string timeframe = "1m", int limit = 100) => Task.CompletedTask;
    }
}
