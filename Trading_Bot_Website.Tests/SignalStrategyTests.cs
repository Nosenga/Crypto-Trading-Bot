using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TradingBot.Data;
using TradingBot.Models;
using TradingBot.Services;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class SignalStrategyTests
{
    [Fact]
    public async Task RSI_oversold_does_not_generate_buy_below_sma50()
    {
        var signals = await GenerateSignalsAsync(latest =>
        {
            latest.Close = 90m;
            latest.SMA50 = 100m;
            latest.RSI = 20m;
        });

        Assert.DoesNotContain(
            signals, signal => signal.Source == "RSI (15m)");
    }

    [Theory]
    [InlineData(99, 30)]
    [InlineData(101, 24)]
    public async Task Bearish_or_non_trending_hourly_candle_blocks_signals(
        decimal macroClose, decimal macroAdx)
    {
        var signals = await GenerateSignalsAsync(
            latest => latest.RSI = 20m,
            macroClose,
            macroAdx);

        Assert.Empty(signals);
    }

    [Fact]
    public async Task Signals_use_15_minute_source_and_candle_timestamp()
    {
        var signals = await GenerateSignalsAsync(
            latest => latest.RSI = 20m);

        var signal = Assert.Single(
            signals.Where(signal => signal.Source == "RSI (15m)"));
        Assert.Equal("RSI (15m)", signal.Source);
        Assert.Equal(
            new DateTime(2026, 12, 1, 12, 15, 0, DateTimeKind.Utc),
            signal.CandleTimestamp);
    }

    [Fact]
    public async Task Micro_target_generates_buy_when_15_minute_rsi_is_below_45()
    {
        var signals = await GenerateSignalsAsync(
            latest => latest.RSI = 44.9m,
            microTargetEnabled: true);

        Assert.Contains(signals, signal =>
            signal.Source == "MicroTarget (15m)" &&
            signal.Type == SignalType.Buy);
    }

    [Fact]
    public async Task Micro_target_does_not_generate_buy_at_rsi_45()
    {
        var signals = await GenerateSignalsAsync(
            latest => latest.RSI = 45m,
            microTargetEnabled: true);

        Assert.DoesNotContain(
            signals, signal => signal.Source == "MicroTarget (15m)");
    }

    [Fact]
    public async Task Generated_signals_expire_one_hour_after_generation()
    {
        var beforeGeneration = DateTime.UtcNow;
        var signals = await GenerateSignalsAsync(latest => latest.RSI = 20m);
        var afterGeneration = DateTime.UtcNow;

        Assert.NotEmpty(signals);
        Assert.All(signals, signal =>
        {
            Assert.NotNull(signal.ExpiresAt);
            Assert.InRange(
                signal.ExpiresAt.Value,
                beforeGeneration.AddMinutes(60),
                afterGeneration.AddMinutes(60));
        });
    }

    [Fact]
    public async Task Bollinger_lower_band_does_not_generate_buy_below_sma50()
    {
        var signals = await GenerateSignalsAsync(latest =>
        {
            latest.Close = 90m;
            latest.SMA50 = 100m;
            latest.BollingerLower = 90m;
        });

        Assert.DoesNotContain(
            signals, signal => signal.Source == "Bollinger Bands (15m)");
    }

    [Fact]
    public async Task Bollinger_reversion_generates_strong_buy_at_lower_band()
    {
        var signals = await GenerateSignalsAsync(latest =>
        {
            latest.Close = 90m;
            latest.BollingerLower = 90m;
        });

        Assert.Contains(signals, signal =>
            signal.Source == "Bollinger Reversion (15m)" &&
            signal.Type == SignalType.StrongBuy);
    }

    [Fact]
    public async Task Bollinger_reversion_generates_sell_at_sma20()
    {
        var signals = await GenerateSignalsAsync(latest =>
        {
            latest.Close = 100m;
            latest.BollingerLower = 90m;
            latest.SMA20 = 100m;
        });

        Assert.Contains(signals, signal =>
            signal.Source == "Bollinger Reversion (15m)" &&
            signal.Type == SignalType.Sell);
    }

    [Fact]
    public async Task Confluence_generates_buy_when_macd_and_rsi_confirm()
    {
        var signals = await GenerateSignalsAsync(latest =>
        {
            latest.MACDLine = 2m;
            latest.MACDSignal = 1m;
            latest.RSI = 60m;
        });

        Assert.Contains(signals, signal =>
            signal.Source == "Confluence (15m)" &&
            signal.Type == SignalType.Buy);
    }

    [Fact]
    public async Task Confluence_generates_sell_when_macd_is_below_signal()
    {
        var signals = await GenerateSignalsAsync(latest =>
        {
            latest.MACDLine = 0.5m;
            latest.MACDSignal = 1m;
            latest.RSI = 60m;
        });

        Assert.Contains(signals, signal =>
            signal.Source == "Confluence (15m)" &&
            signal.Type == SignalType.Sell);
    }

    [Fact]
    public async Task Confluence_generates_sell_when_rsi_is_overbought()
    {
        var signals = await GenerateSignalsAsync(latest =>
        {
            latest.MACDLine = 2m;
            latest.MACDSignal = 1m;
            latest.RSI = 76m;
        });

        Assert.Contains(signals, signal =>
            signal.Source == "Confluence (15m)" &&
            signal.Type == SignalType.Sell);
    }

    [Fact]
    public async Task Volume_breakout_requires_elevated_volume_and_price_confirmation()
    {
        var aboveSma = await GenerateSignalsAsync(latest =>
        {
            latest.Volume = 151m;
            latest.Close = 101m;
            latest.High = 102m;
        });

        Assert.Contains(aboveSma, signal =>
            signal.Source == "Volume Breakout (15m)" &&
            signal.Type == SignalType.StrongBuy);

        var brokeHigh = await GenerateSignalsAsync(latest =>
        {
            latest.Volume = 151m;
            latest.Close = 102m;
            latest.High = 103m;
            latest.SMA20 = 103m;
        });

        Assert.Contains(brokeHigh, signal =>
            signal.Source == "Volume Breakout (15m)" &&
            signal.Type == SignalType.StrongBuy);

        var noPriceConfirmation = await GenerateSignalsAsync(latest =>
        {
            latest.Volume = 200m;
            latest.Close = 100m;
        });

        Assert.DoesNotContain(noPriceConfirmation, signal =>
            signal.Source == "Volume Breakout (15m)");

        var insufficientVolume = await GenerateSignalsAsync(latest =>
        {
            latest.Volume = 150m;
            latest.Close = 102m;
            latest.High = 103m;
            latest.SMA20 = 103m;
        });

        Assert.DoesNotContain(insufficientVolume, signal =>
            signal.Source == "Volume Breakout (15m)");

        var belowSmaWithoutBreakout = await GenerateSignalsAsync(latest =>
        {
            latest.Close = 99m;
            latest.Volume = 100m;
            latest.SMA20 = 100m;
        });

        Assert.DoesNotContain(belowSmaWithoutBreakout, signal =>
            signal.Source == "Volume Breakout (15m)");
    }

    private static async Task<List<Signal>> GenerateSignalsAsync(
        Action<MarketData> customizeLatest,
        decimal macroClose = 101m,
        decimal macroAdx = 30m,
        bool microTargetEnabled = false)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var now = new DateTime(
            2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        context.MarketData.Add(new MarketData
        {
            Symbol = "BTCUSDT",
            Timeframe = "1h",
            Open = 100m,
            High = 102m,
            Low = 99m,
            Close = macroClose,
            Volume = 100m,
            Timestamp = now,
            CloseTime = now.AddHours(1),
            IsClosed = true,
            SMA50 = 100m,
            ADX = macroAdx
        });

        var candles = Enumerable.Range(0, 50)
            .Select(index => new MarketData
            {
                Symbol = "BTCUSDT",
                Timeframe = "15m",
                Open = 100m,
                High = 101m,
                Low = 99m,
                Close = 100m,
                Volume = 100m,
                Timestamp = now.AddMinutes(index * 15),
                CloseTime = now.AddMinutes((index + 1) * 15),
                IsClosed = true,
                SMA20 = 100m,
                SMA50 = 100m,
                RSI = 60m,
                MACDLine = 1m,
                MACDSignal = 0.5m,
                BollingerUpper = 110m,
                BollingerLower = 90m
            })
            .ToList();
        customizeLatest(candles[^1]);
        context.MarketData.AddRange(candles);
        await context.SaveChangesAsync();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TradingBot:AllowedSymbols:0"] = "BTCUSDT",
                ["TradingBot:MicroTargetMode:Enabled"] =
                    microTargetEnabled.ToString()
            })
            .Build();
        var service = new SignalService(
            context,
            new TestMarketDataService(),
            new TestNewsService(),
            NullLogger<SignalService>.Instance,
            configuration);

        return await service.GenerateSignalsAsync("BTCUSDT");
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
