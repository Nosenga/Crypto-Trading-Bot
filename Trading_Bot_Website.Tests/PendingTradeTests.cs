using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TradingBot.Core.Interfaces;
using TradingBot.Data;
using TradingBot.Models;
using TradingBot.Services;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class PendingTradeTests
{
    [Fact]
    public async Task Unknown_market_order_outcome_keeps_trade_pending_without_deducting_balance()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var startingBalance = (await context.Portfolio.SingleAsync()).CurrentBalance;
        var broker = new TestBroker
        {
            MarketOrderException = new TimeoutException("Broker response timed out.")
        };
        var service = CreateTradingService(context, broker);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ExecuteTradeAsync("BTCUSDT", TradeType.Buy, 0.001m));

        context.ChangeTracker.Clear();
        var trade = await context.Trades.SingleAsync();
        var portfolio = await context.Portfolio.SingleAsync();

        Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.Equal(TradeStatus.Pending, trade.Status);
        Assert.StartsWith($"CLIENT:{broker.LastClientOrderId}", trade.Notes);
        Assert.Contains("PENDING_RECONCILIATION:", trade.Notes);
        Assert.Equal(startingBalance, portfolio.CurrentBalance);
        Assert.Equal(1, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Pending_trade_with_matching_client_order_is_resolved_as_executed()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var startingBalance = (await context.Portfolio.SingleAsync()).CurrentBalance;
        var broker = new TestBroker { OrderByClientId = new object() };
        context.Trades.Add(new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 50_000m,
            Quantity = 0.001m,
            TotalValue = 50m,
            Status = TradeStatus.Pending,
            Notes = "CLIENT:TB-test"
        });
        await context.SaveChangesAsync();

        var service = CreateTradingService(context, broker);
        await service.ResolvePendingTradesAsync();

        var trade = await context.Trades.SingleAsync();
        var portfolio = await context.Portfolio.SingleAsync();
        Assert.Equal(TradeStatus.Executed, trade.Status);
        Assert.Contains("Resolved: Filled", trade.Notes);
        Assert.Equal("TB-test", broker.LastLookupClientOrderId);
        Assert.Equal(startingBalance - 50.05m, portfolio.CurrentBalance);
    }

    [Fact]
    public async Task Pending_trade_without_matching_client_order_is_cancelled()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        context.Trades.Add(new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 50_000m,
            Quantity = 0.001m,
            TotalValue = 50m,
            Status = TradeStatus.Pending,
            ExecutedAt = DateTime.UtcNow,
            Notes = "CLIENT:TB-test"
        });
        await context.SaveChangesAsync();

        var service = CreateTradingService(context, new TestBroker());
        await service.ResolvePendingTradesAsync();

        var trade = await context.Trades.SingleAsync();
        Assert.Equal(TradeStatus.Cancelled, trade.Status);
        Assert.Null(trade.ExecutedAt);
        Assert.Contains("Resolved: Cancelled", trade.Notes);
    }

    [Fact]
    public async Task Pending_trade_stays_pending_when_client_order_lookup_fails()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        context.Trades.Add(new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 50_000m,
            Quantity = 0.001m,
            TotalValue = 50m,
            Status = TradeStatus.Pending,
            Notes = "CLIENT:TB-test"
        });
        await context.SaveChangesAsync();

        var broker = new TestBroker
        {
            OrderLookupException = new TimeoutException("Lookup timed out.")
        };
        var service = CreateTradingService(context, broker);
        await service.ResolvePendingTradesAsync();

        var trade = await context.Trades.SingleAsync();
        Assert.Equal(TradeStatus.Pending, trade.Status);
        Assert.Equal("CLIENT:TB-test", trade.Notes);
    }

    [Fact]
    public async Task Definite_market_order_rejection_cancels_pending_trade()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var startingBalance = (await context.Portfolio.SingleAsync()).CurrentBalance;
        var broker = new TestBroker
        {
            MarketOrderException = new OrderRejectedException("Insufficient funds.")
        };
        var service = CreateTradingService(context, broker);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ExecuteTradeAsync("BTCUSDT", TradeType.Buy, 0.001m));

        context.ChangeTracker.Clear();
        var trade = await context.Trades.SingleAsync();
        var portfolio = await context.Portfolio.SingleAsync();

        Assert.Equal(TradeStatus.Cancelled, trade.Status);
        Assert.StartsWith("REJECTED:", trade.Notes);
        Assert.Null(trade.ExecutedAt);
        Assert.Equal(startingBalance, portfolio.CurrentBalance);
        Assert.Equal(1, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Successful_market_order_records_net_quantity_and_actual_fill_values()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var startingBalance = (await context.Portfolio.SingleAsync()).CurrentBalance;
        var broker = new TestBroker
        {
            MarketOrderFill = new TradeFill(
                "test-order", 0.001m, 50_100m, 0.000001m, "BTC")
        };
        var service = CreateTradingService(context, broker);

        var trade = await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, 0.001m);

        Assert.Equal(0.000999m, trade.Quantity);
        Assert.Equal(50_100m, trade.EntryPrice);
        Assert.Equal(50.1m, trade.TotalValue);
        Assert.Equal(0.0501m, trade.Fees);
        Assert.Equal(startingBalance - 50.1m,
            (await context.Portfolio.SingleAsync()).CurrentBalance);
    }

    [Fact]
    public async Task Close_trade_uses_actual_fill_price_and_fee()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var startingBalance = (await context.Portfolio.SingleAsync()).CurrentBalance;
        var trade = new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 50_000m,
            Quantity = 0.999m,
            TotalValue = 50_000m,
            Fees = 50m,
            Status = TradeStatus.Executed,
            ExecutedAt = DateTime.UtcNow,
            Notes = "test-order"
        };
        context.Trades.Add(trade);
        await context.SaveChangesAsync();

        var broker = new TestBroker
        {
            ClosingOrderFill = new TradeFill(
                "test-close", 0.999m, 51_000m, 0.01m, "USDT")
        };
        var service = CreateTradingService(context, broker);
        await service.CloseTradeAsync(trade.Id);

        Assert.Equal(TradeStatus.Closed, trade.Status);
        Assert.Equal(51_000m, trade.ExitPrice);
        Assert.Equal(50.01m, trade.Fees);
        Assert.Equal(898.99m, trade.ProfitLoss);
        Assert.Equal(startingBalance + 50_948.99m,
            (await context.Portfolio.SingleAsync()).CurrentBalance);
    }

    private static TradingBotService CreateTradingService(
        AppDbContext context, TestBroker broker)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TradingBot:MaxPositionSize"] = "1000",
                ["TradingBot:MaxOpenPositions"] = "10"
            })
            .Build();

        return new TradingBotService(
            context,
            new TestMarketDataService(),
            broker,
            configuration,
            NullLogger<TradingBotService>.Instance,
            new TestSafetyService { IsArmed = true });
    }

    private sealed class TestBroker : IBrokerClient
    {
        public Exception? MarketOrderException { get; init; }
        public TradeFill? MarketOrderFill { get; init; }
        public TradeFill? ClosingOrderFill { get; init; }
        public int MarketOrderCalls { get; private set; }
        public string? LastClientOrderId { get; private set; }
        public object? OrderByClientId { get; init; }
        public string? LastLookupClientOrderId { get; private set; }
        public Exception? OrderLookupException { get; init; }

        public Task InitializeAsync(IEnumerable<string> symbols) => Task.CompletedTask;
        public Task<decimal> NormalizeQuantityAsync(string symbol, decimal quantity) =>
            Task.FromResult(quantity);
        public Task<decimal> GetCurrentPriceAsync(string symbol) =>
            Task.FromResult(50_000m);
        public Task<List<MarketData>> GetHistoricalCandlesAsync(
            string symbol, DateTime from, DateTime to, string timeframe = "1h") =>
            Task.FromResult(new List<MarketData>());
        public Task<decimal> GetAvailableBalanceAsync(string quoteCurrency) =>
            Task.FromResult(1_000_000m);

        public Task<TradeFill> PlaceMarketOrderAsync(
            string symbol, string side, decimal quantity, string clientOrderId)
        {
            MarketOrderCalls++;
            LastClientOrderId = clientOrderId;
            return MarketOrderException is null
                ? Task.FromResult(MarketOrderFill ??
                    new TradeFill("test-order", quantity, 50_000m, 0m, "USDT"))
                : Task.FromException<TradeFill>(MarketOrderException);
        }

        public Task<TradeFill> PlaceClosingMarketOrderAsync(
            string symbol, string side, decimal quantity) =>
            Task.FromResult(ClosingOrderFill ??
                new TradeFill("test-close-order", quantity, 50_000m, 0m, "USDT"));
        public Task<string> PlaceLimitOrderAsync(
            string symbol, string side, decimal quantity, decimal price) =>
            Task.FromResult("test-limit-order");
        public Task<List<Trade>> GetOpenExchangePositionsAsync() =>
            Task.FromResult(new List<Trade>());
        public Task<string> PlaceOcoOrderAsync(
            string symbol, string side, decimal quantity,
            decimal stopPrice, decimal limitPrice) =>
            Task.FromResult("test-oco");
        public Task<(decimal StopPrice, decimal LimitPrice)> NormalizeOcoPricesAsync(
            string symbol, decimal stopPrice, decimal limitPrice) =>
            Task.FromResult((stopPrice, limitPrice));
        public Task SyncOpenTradesAsync(AppDbContext db, ILogger logger) =>
            Task.CompletedTask;
        public Task<bool> CancelOrderAsync(string orderId) => Task.FromResult(true);
        public Task<bool> CancelOcoAsync(string symbol, string listClientOrderId) =>
            Task.FromResult(true);
        public Task<object> GetOrderStatusAsync(string orderId) =>
            Task.FromResult<object>(new { Id = orderId, Status = "FILLED" });
        public Task<object?> GetOrderByClientIdAsync(
            string symbol, string clientOrderId)
        {
            LastLookupClientOrderId = clientOrderId;
            if (OrderLookupException is not null)
                return Task.FromException<object?>(OrderLookupException);

            return Task.FromResult(OrderByClientId);
        }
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
        public Task<List<MarketData>> CalculateIndicatorsAsync(List<MarketData> data) =>
            Task.FromResult(data);
        public Task RefreshRecentCandlesAsync(
            string symbol, string timeframe = "1m", int limit = 100) =>
            Task.CompletedTask;
    }

    private sealed class TestSafetyService : ISafetyService
    {
        public bool IsArmed { get; set; }
        public bool IsKillSwitchActive { get; private set; }
        public DateTime? KillSwitchAt { get; private set; }
        public string? KillSwitchReason { get; private set; }

        public void ArmTrading() => IsArmed = true;
        public void DisarmTrading() => IsArmed = false;
        public void ActivateKillSwitch(string reason)
        {
            IsKillSwitchActive = true;
            KillSwitchReason = reason;
            KillSwitchAt = DateTime.UtcNow;
        }
        public void DeactivateKillSwitch()
        {
            IsKillSwitchActive = false;
            KillSwitchReason = null;
            KillSwitchAt = null;
        }
        public void UpdateHighWaterMark(Portfolio portfolio)
        {
            if (portfolio.TotalEquity > portfolio.HighWaterMark)
                portfolio.HighWaterMark = portfolio.TotalEquity;
        }
    }
}
