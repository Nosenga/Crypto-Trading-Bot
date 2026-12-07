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
        }, macroAdx: 19m);

        Assert.DoesNotContain(
            signals, signal => signal.Source == "RSI (15m)");
    }

    [Theory]
    [InlineData(99, 30)]
    [InlineData(101, 24)]
    public async Task Bearish_or_non_trending_hourly_candle_blocks_trend_buys(
        decimal macroClose, decimal macroAdx)
    {
        var signals = await GenerateSignalsAsync(
            latest =>
            {
                latest.SMA20 = 101m;
                latest.SMA50 = 100m;
                latest.MACDLine = 2m;
                latest.MACDSignal = 1m;
            },
            macroClose,
            macroAdx);

        Assert.DoesNotContain(signals, signal =>
            signal.Type is SignalType.Buy or SignalType.StrongBuy &&
            signal.Source is "MA Crossover (15m)" or
                "MACD (15m)" or
                "Confluence (15m)" or
                "Volume Breakout (15m)" or
                "Bollinger Bands (15m)");
    }

    [Fact]
    public async Task Signals_use_15_minute_source_and_candle_timestamp()
    {
        var signals = await GenerateSignalsAsync(
            latest => latest.RSI = 20m,
            macroAdx: 19m);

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
            macroClose: 99m,
            macroAdx: 30m,
            microTargetEnabled: true,
            candleCount: 50);

        Assert.Contains(signals, signal =>
            signal.Source == "MicroTarget (15m)" &&
            signal.Type == SignalType.Buy);
    }

    [Fact]
    public async Task No_1h_macro_row_does_not_crash_and_micro_target_still_fires()
    {
        var signals = await GenerateSignalsAsync(
            latest => latest.RSI = 44m,
            microTargetEnabled: true,
            includeMacroCandle: false,
            candleCount: 50);

        Assert.Contains(signals, signal =>
            signal.Source == "MicroTarget (15m)" &&
            signal.Type == SignalType.Buy);
    }

    [Fact]
    public async Task Empty_15m_list_returns_no_signals_without_throwing()
    {
        var signals = await GenerateSignalsAsync(
            _ => { },
            candleCount: 0,
            microTargetEnabled: true);

        Assert.Empty(signals);
    }

    [Fact]
    public async Task Null_1h_ADX_skips_RSI_and_Bollinger_reversion_without_throwing()
    {
        var signals = await GenerateSignalsAsync(
            latest =>
            {
                latest.Close = 90m;
                latest.RSI = 20m;
                latest.BollingerLower = 90m;
            },
            macroAdx: null);

        Assert.DoesNotContain(
            signals, signal => signal.Source == "RSI (15m)");
        Assert.DoesNotContain(
            signals, signal => signal.Source == "Bollinger Reversion (15m)");
    }

    [Fact]
    public async Task RSI_sell_is_generated_in_trending_regime_for_open_trade_exit()
    {
        var signals = await GenerateSignalsAsync(
            latest => latest.RSI = 80m,
            macroClose: 99m,
            macroAdx: 30m);

        Assert.Contains(signals, signal =>
            signal.Source == "RSI (15m)" &&
            signal.Type == SignalType.StrongSell);
    }

    [Fact]
    public async Task Bollinger_reversion_sell_is_generated_in_trending_regime()
    {
        var signals = await GenerateSignalsAsync(
            latest =>
            {
                latest.Close = 100m;
                latest.SMA20 = 100m;
            },
            macroAdx: 30m);

        Assert.Contains(signals, signal =>
            signal.Source == "Bollinger Reversion (15m)" &&
            signal.Type == SignalType.Sell);
    }

    [Fact]
    public async Task Micro_target_buy_requires_50_closed_15m_candles()
    {
        var fewerThan50Candles = await GenerateSignalsAsync(
            latest =>
            {
                latest.RSI = 44m;
                latest.SMA20 = 101m;
            },
            microTargetEnabled: true,
            candleCount: 49,
            includeMacroCandle: false);
        var exactly50Candles = await GenerateSignalsAsync(
            latest =>
            {
                latest.RSI = 44m;
                latest.SMA20 = 101m;
            },
            microTargetEnabled: true,
            candleCount: 50,
            includeMacroCandle: false);

        Assert.Empty(fewerThan50Candles);
        Assert.Contains(exactly50Candles, signal =>
            signal.Source == "MicroTarget (15m)" &&
            signal.Type == SignalType.Buy);
    }

    [Fact]
    public async Task Bearish_1h_macro_still_emits_MA_cross_sell_for_open_trade_exit()
    {
        var signals = await GenerateSignalsAsync(
            latest =>
            {
                latest.SMA20 = 99m;
                latest.SMA50 = 100m;
            },
            macroClose: 99m,
            macroAdx: 30m,
            candleCount: 2);

        Assert.Contains(signals, signal =>
            signal.Source == "MA Crossover (15m)" &&
            signal.Type == SignalType.Sell);
    }

    [Fact]
    public async Task Bearish_1h_macro_still_emits_MACD_sell()
    {
        var signals = await GenerateSignalsAsync(
            latest => latest.MACDLine = -1m,
            macroClose: 99m,
            macroAdx: 30m,
            candleCount: 2);

        Assert.Contains(signals, signal =>
            signal.Source == "MACD (15m)" &&
            signal.Type == SignalType.Sell);
    }

    [Fact]
    public async Task Bollinger_breakout_buys_only_in_trend_and_reversion_only_in_range()
    {
        var trendingBreakout = await GenerateSignalsAsync(
            latest =>
            {
                latest.Close = 100m;
                latest.BollingerLower = 100m;
            });
        var bearishBreakout = await GenerateSignalsAsync(
            latest =>
            {
                latest.Close = 100m;
                latest.BollingerLower = 100m;
            },
            macroClose: 99m,
            macroAdx: 30m);
        var trendingReversion = await GenerateSignalsAsync(
            latest =>
            {
                latest.Close = 90m;
                latest.BollingerLower = 90m;
            });
        var rangingReversion = await GenerateSignalsAsync(
            latest =>
            {
                latest.Close = 90m;
                latest.BollingerLower = 90m;
            },
            macroClose: 99m,
            macroAdx: 19m);

        Assert.Contains(trendingBreakout, signal =>
            signal.Source == "Bollinger Bands (15m)" &&
            signal.Type == SignalType.Buy);
        Assert.DoesNotContain(bearishBreakout, signal =>
            signal.Source == "Bollinger Bands (15m)" &&
            signal.Type == SignalType.Buy);
        Assert.DoesNotContain(trendingReversion, signal =>
            signal.Source == "Bollinger Reversion (15m)" &&
            signal.Type == SignalType.StrongBuy);
        Assert.Contains(rangingReversion, signal =>
            signal.Source == "Bollinger Reversion (15m)" &&
            signal.Type == SignalType.StrongBuy);
    }

    [Fact]
    public async Task Bearish_1h_macro_does_not_suppress_sell_for_open_trend_position()
    {
        var signals = await GenerateSignalsAsync(
            latest =>
            {
                latest.Close = 120m;
                latest.SMA20 = 99m;
                latest.SMA50 = 100m;
                latest.MACDLine = -1m;
                latest.BollingerUpper = 110m;
            },
            macroClose: 99m,
            macroAdx: 30m,
            candleCount: 2);

        Assert.Contains(signals, signal =>
            signal.Source == "MA Crossover (15m)" &&
            signal.Type == SignalType.Sell);
        Assert.Contains(signals, signal =>
            signal.Source == "MACD (15m)" &&
            signal.Type == SignalType.Sell);
        Assert.Contains(signals, signal =>
            signal.Source == "Confluence (15m)" &&
            signal.Type == SignalType.Sell);
        Assert.Contains(signals, signal =>
            signal.Source == "Bollinger Bands (15m)" &&
            signal.Type == SignalType.Sell);
    }

    [Fact]
    public async Task RSI_generates_signal_in_ranging_regime()
    {
        var signals = await GenerateSignalsAsync(
            latest => latest.RSI = 20m,
            macroClose: 99m,
            macroAdx: 19m);

        Assert.Contains(signals, signal => signal.Source == "RSI (15m)");
    }

    [Fact]
    public async Task MA_cross_is_suppressed_when_hourly_adx_is_below_25()
    {
        var signals = await GenerateSignalsAsync(
            latest =>
            {
                latest.SMA20 = 101m;
                latest.SMA50 = 100m;
            },
            macroAdx: 24m);

        Assert.DoesNotContain(
            signals, signal => signal.Source == "MA Crossover (15m)");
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
    public async Task Signal_15m_expires_one_bar_after_source_candle_close()
    {
        var beforeGeneration = DateTime.UtcNow;
        var signals = await GenerateSignalsAsync(
            latest => latest.RSI = 20m,
            macroAdx: 19m);
        var afterGeneration = DateTime.UtcNow;

        Assert.NotEmpty(signals);
        var signal = Assert.Single(signals.Where(item =>
            item.Source == "RSI (15m)"));
        Assert.Equal(signal.CandleTimestamp.AddMinutes(30), signal.ExpiresAt);
        Assert.True(signal.ExpiresAt < beforeGeneration.AddMinutes(60));
        Assert.True(afterGeneration >= beforeGeneration);
    }

    [Fact]
    public async Task Signal_15m_is_not_executable_25_minutes_after_candle_close()
    {
        var signals = await GenerateSignalsAsync(
            latest => latest.RSI = 20m, macroAdx: 19m);
        var signal = Assert.Single(signals.Where(item =>
            item.Source == "RSI (15m)"));
        var twentyFiveMinutesAfterClose = signal.CandleTimestamp.AddMinutes(40);
        Assert.True(twentyFiveMinutesAfterClose > signal.ExpiresAt);
        Assert.Equal(signal.CandleTimestamp.AddMinutes(30), signal.ExpiresAt);
    }

    [Fact]
    public void Signal_15m_with_19_00_16_generation_expires_at_19_15_and_is_executable_at_19_10()
    {
        var day = new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);
        var signal = new Signal
        {
            Source = "RSI (15m)",
            CandleTimestamp = day.AddHours(18).AddMinutes(45),
            GeneratedAt = day.AddHours(19).AddMinutes(0).AddSeconds(16)
        };
        var method = typeof(SignalService).GetMethod(
            "CalculateExpiry", System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic)!;
        signal.ExpiresAt = (DateTime)method.Invoke(null, new object[] { signal })!;

        var at1910 = day.AddHours(19).AddMinutes(10);
        Assert.Equal(day.AddHours(19).AddMinutes(15), signal.ExpiresAt);
        // The auto-trader considers a signal active while ExpiresAt is after its cycle time.
        Assert.True(signal.ExpiresAt > at1910);
    }

    [Fact]
    public void Signal_1h_still_expires_60_minutes_after_generation()
    {
        var generated = DateTime.UtcNow;
        var signal = new Signal { Source = "Example (1h)", GeneratedAt = generated };
        var method = typeof(SignalService).GetMethod(
            "CalculateExpiry", System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic)!;
        Assert.Equal(generated.AddMinutes(60), method.Invoke(null, new object[] { signal }));
    }

    [Fact]
    public void News_veto_does_not_overwrite_an_existing_signal_rejection_reason()
    {
        var signal = new Signal { RejectionReason = "Drift guard rejected the signal." };
        var method = typeof(SignalService).GetMethod(
            "SetNewsVetoReasonIfMissing", System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic)!;

        Assert.False((bool)method.Invoke(null, new object[] { signal })!);
        Assert.Equal("Drift guard rejected the signal.", signal.RejectionReason);
    }

    [Fact]
    public async Task Signal_15m_delayed_generation_does_not_extend_candle_expiry()
    {
        var candleOpen = DateTime.UtcNow.AddMinutes(-20);
        var signals = await GenerateSignalsAsync(latest =>
        {
            latest.Timestamp = candleOpen;
            latest.RSI = 20m;
        }, macroAdx: 19m);
        var signal = Assert.Single(signals.Where(item =>
            item.Source == "RSI (15m)"));
        Assert.True(signal.ExpiresAt > signal.GeneratedAt);
        Assert.Equal(candleOpen.AddMinutes(30), signal.ExpiresAt);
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
        }, macroAdx: 19m);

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
        }, macroAdx: 19m);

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
        decimal? macroAdx = 30m,
        bool microTargetEnabled = false,
        int candleCount = 50,
        bool includeMacroCandle = true)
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
        if (includeMacroCandle)
        {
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
        }

        var candles = Enumerable.Range(0, candleCount)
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
        if (candles.Count > 0)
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
