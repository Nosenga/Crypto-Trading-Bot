using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TradingBot.Core.Interfaces;
using TradingBot.Data;
using TradingBot.Models;
using TradingBot.Services;
using Xunit;
using static Trading_Bot_Website.Tests.TradingBotTestHelper;

namespace Trading_Bot_Website.Tests;

public sealed class BinanceBackoffTests
{
    [Fact]
    public void Price_zero_from_binance_is_invalid_payload_not_ok()
    {
        var result = PriceResult.Ok(0m);
        Assert.Equal(PriceStatus.InvalidPayload, result.Status);
        Assert.Equal(0m, result.Price);
    }

    [Fact]
    public async Task Failed_price_fetch_does_not_trigger_stop_loss()
    {
        await using var db = await TestDb.CreateAsync();
        var trade = AddOpenTrade(db.Context, stopLoss: 49_000m);
        var broker = new TestBroker
        {
            CurrentPriceCallback = _ => Task.FromException<decimal>(
                new HttpRequestException("price unavailable"))
        };
        var service = CreateTradingService(db.Context, broker);

        Assert.False(await service.CheckStopLossAndTakeProfitAsync());
        Assert.Equal(TradeStatus.Executed, trade.Status);
        Assert.Equal(0, broker.ClosingOrderCalls);
    }

    [Fact]
    public async Task Failed_price_fetch_does_not_change_equity()
    {
        await using var db = await TestDb.CreateAsync();
        AddOpenTrade(db.Context);
        var portfolio = await db.Context.Portfolio.SingleAsync();
        portfolio.CurrentBalance = 500m;
        portfolio.TotalEquity = 600m;
        await db.Context.SaveChangesAsync();
        var broker = new TestBroker
        {
            CurrentPriceCallback = _ => Task.FromException<decimal>(
                new HttpRequestException("price unavailable"))
        };

        await CreateTradingService(db.Context, broker).UpdatePortfolioAsync();
        Assert.Equal(600m, portfolio.TotalEquity);
    }

    [Fact]
    public async Task Buy_aborts_without_order_when_price_fetch_fails()
    {
        await using var db = await TestDb.CreateAsync();
        var broker = new TestBroker
        {
            CurrentPriceCallback = _ => Task.FromException<decimal>(
                new HttpRequestException("price unavailable"))
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateTradingService(db.Context, broker).ExecuteTradeAsync(
                "BTCUSDT", TradeType.Buy, 0.001m));
        Assert.Contains("price fetch", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Wrapper_throws_on_non_ok_status()
    {
        var feed = new BinancePriceFeed(NullLogger<BinancePriceFeed>.Instance,
            new ConfigurationBuilder().Build(), new BinanceBackoffGate());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            feed.GetCurrentPriceAsync(" "));
    }

    [Fact]
    public void Rate_limit_429_opens_backoff_gate_and_honours_retry_after()
    {
        var clock = new FakeClock();
        var gate = new BinanceBackoffGate(clock);
        Assert.True(gate.RecordRateLimit(System.Net.HttpStatusCode.TooManyRequests,
            new[] { new KeyValuePair<string, IEnumerable<string>>(
                "Retry-After", new[] { "37" }) }, null, out var delay));
        Assert.Equal(TimeSpan.FromSeconds(37), delay);
        Assert.True(gate.TryGetRetryAfter(out _));
    }

    [Fact]
    public void Ban_418_keeps_gate_closed_until_ban_end()
    {
        var clock = new FakeClock();
        var gate = new BinanceBackoffGate(clock);
        var until = clock.GetUtcNow().AddMinutes(8).ToUnixTimeMilliseconds();
        Assert.True(gate.RecordRateLimit((System.Net.HttpStatusCode)418,
            null, $"IP banned until {until}", out var delay));
        Assert.Equal(TimeSpan.FromMinutes(8), delay);
        clock.Advance(TimeSpan.FromMinutes(7));
        Assert.True(gate.IsClosed);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False(gate.IsClosed);
    }

    [Fact]
    public async Task Calls_during_backoff_return_rate_limited_without_hitting_binance()
    {
        var clock = new FakeClock();
        var gate = new BinanceBackoffGate(clock);
        gate.RecordRateLimit(System.Net.HttpStatusCode.TooManyRequests,
            null, null, out _);
        var feed = new BinancePriceFeed(NullLogger<BinancePriceFeed>.Instance,
            new ConfigurationBuilder().Build(), gate);

        var result = await feed.GetCurrentPriceResultAsync("BTCUSDT");
        Assert.Equal(PriceStatus.RateLimited, result.Status);
        Assert.Equal(TimeSpan.FromSeconds(5), result.RetryAfter);
    }

    [Fact]
    public void Backoff_doubles_up_to_cap_when_no_retry_after()
    {
        var gate = new BinanceBackoffGate(new FakeClock());
        var delays = new List<TimeSpan>();
        for (var i = 0; i < 8; i++)
        {
            gate.RecordRateLimit(System.Net.HttpStatusCode.TooManyRequests,
                null, null, out var delay);
            delays.Add(delay);
        }
        Assert.Equal(new[] { 5, 10, 20, 40, 80, 160, 300, 300 },
            delays.Select(delay => (int)delay.TotalSeconds));
    }

    [Fact]
    public async Task Rate_limited_cancel_returns_failed_or_unknown_and_places_no_sell()
    {
        var gate = new BinanceBackoffGate(new FakeClock());
        gate.RecordRateLimit(System.Net.HttpStatusCode.TooManyRequests,
            null, null, out _);
        var feed = new BinancePriceFeed(NullLogger<BinancePriceFeed>.Instance,
            new ConfigurationBuilder().Build(), gate);
        var realBroker = new BinanceBroker(NullLogger<BinanceBroker>.Instance,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TradingBot:Binance:ApiKey"] = "test",
                ["TradingBot:Binance:ApiSecret"] = "test",
                ["TradingBot:Binance:EnableLiveOrders"] = "true"
            }).Build(), new TestSafetyService { IsArmed = true }, feed, gate);
        var cancellation = await realBroker.CancelOcoAsync("BTCUSDT", "test-oco");
        Assert.Equal(OcoCancellationStatus.FailedOrUnknown, cancellation.Status);

        await using var db = await TestDb.CreateAsync();
        var trade = AddOpenTrade(db.Context, stopLoss: 49_000m,
            ocoListId: "open-oco");
        var broker = new TestBroker
        {
            CurrentPrice = 48_000m,
            OcoCancellationOutcome = OcoCancellationStatus.FailedOrUnknown,
            OcoCancellationReason = "rate limited"
        };

        Assert.False(await CreateTradingService(db.Context, broker)
            .CheckStopLossAndTakeProfitAsync());
        Assert.Equal(TradeStatus.Executed, trade.Status);
        Assert.Equal(0, broker.ClosingOrderCalls);
    }

    [Fact]
    public async Task Rate_limited_order_placement_is_not_retried()
    {
        var clock = new FakeClock();
        var gate = new BinanceBackoffGate(clock);
        gate.RecordRateLimit(System.Net.HttpStatusCode.TooManyRequests,
            null, null, out _);
        var feed = new BinancePriceFeed(NullLogger<BinancePriceFeed>.Instance,
            new ConfigurationBuilder().Build(), gate);
        var broker = new BinanceBroker(NullLogger<BinanceBroker>.Instance,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TradingBot:Binance:ApiKey"] = "test",
                ["TradingBot:Binance:ApiSecret"] = "test",
                ["TradingBot:Binance:EnableLiveOrders"] = "true"
            }).Build(), new TestSafetyService { IsArmed = true }, feed, gate);

        var error = await Assert.ThrowsAsync<OrderRejectedException>(() =>
            broker.PlaceMarketOrderAsync("BTCUSDT", "BUY", 0.001m, "test-client-id"));
        Assert.Contains("backoff", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Stop_loss_monitor_skips_cycle_during_backoff_and_logs_once()
    {
        await using var db = await TestDb.CreateAsync();
        AddOpenTrade(db.Context, stopLoss: 49_000m);
        var priceReads = 0;
        var broker = new TestBroker
        {
            CurrentPriceCallback = _ =>
            {
                priceReads++;
                return Task.FromResult(48_000m);
            }
        };
        var service = CreateTradingService(db.Context, broker);
        var services = new ServiceCollection()
            .AddScoped<TradingBot.Services.ITradingBotService>(_ => service)
            .BuildServiceProvider();
        var clock = new FakeClock();
        var gate = new BinanceBackoffGate(clock);
        gate.RecordRateLimit(System.Net.HttpStatusCode.TooManyRequests,
            null, null, out _);
        var logger = new CountingLogger();
        var worker = new StopLossMonitorWorker(services, logger, gate);

        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(TimeSpan.FromSeconds(5.2));
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(0, priceReads);
        Assert.Equal(1, logger.Warnings);
    }

    private static Trade AddOpenTrade(AppDbContext context,
        decimal? stopLoss = null, string? ocoListId = null)
    {
        var trade = new Trade
        {
            Symbol = "BTCUSDT", Type = TradeType.Buy, EntryPrice = 50_000m,
            Quantity = 0.001m, TotalValue = 50m, StopLoss = stopLoss,
            OcoListId = ocoListId, Status = TradeStatus.Executed,
            ExecutedAt = DateTime.UtcNow, Notes = "test-order"
        };
        context.Trades.Add(trade);
        context.SaveChanges();
        return trade;
    }

    private sealed class TestDb : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private TestDb(SqliteConnection connection, AppDbContext context)
            => (_connection, Context) = (connection, context);
        internal AppDbContext Context { get; }
        internal static async Task<TestDb> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).Options;
            var context = new AppDbContext(options);
            await context.Database.EnsureCreatedAsync();
            return new TestDb(connection, context);
        }
        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset _utcNow = DateTimeOffset.Parse("2026-12-07T00:00:00Z");
        public override DateTimeOffset GetUtcNow() => _utcNow;
        internal void Advance(TimeSpan duration) => _utcNow += duration;
    }

    private sealed class CountingLogger : Microsoft.Extensions.Logging.ILogger<StopLossMonitorWorker>
    {
        internal int Warnings { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning)
                Warnings++;
        }
    }
}
