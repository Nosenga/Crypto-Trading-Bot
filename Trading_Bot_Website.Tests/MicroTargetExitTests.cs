using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using TradingBot.Data;
using TradingBot.Models;
using Xunit;

namespace Trading_Bot_Website.Tests;

public class MicroTargetExitTests
{
    [Fact]
    public async Task Micro_exit_does_not_trigger_at_100_50_for_entry_100()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        var trade = CreateOpenMicroTrade(strategy.Name);
        context.Trades.Add(trade);
        await context.SaveChangesAsync();

        var service = TradingBotTestHelper.CreateTradingService(
            context,
            new TradingBotTestHelper.TestBroker
            {
                CurrentPrice = 100.50m,
                NormalizeOcoPricesToCents = true
            });

        Assert.False(await service.CheckStopLossAndTakeProfitAsync());
        Assert.Equal(TradeStatus.Executed, trade.Status);
    }

    [Fact]
    public async Task Micro_exit_triggers_at_100_70_and_nets_about_0_50_percent()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        var trade = CreateOpenMicroTrade(strategy.Name);
        context.Trades.Add(trade);
        await context.SaveChangesAsync();

        var service = TradingBotTestHelper.CreateTradingService(
            context,
            new TradingBotTestHelper.TestBroker
            {
                CurrentPrice = 100.70m,
                NormalizeOcoPricesToCents = true,
                ClosingOrderFill = new TradeFill(
                    "micro-target-close", 1m, 100.70m, 0.1007m, "USDT")
            });

        Assert.True(await service.CheckStopLossAndTakeProfitAsync());
        Assert.Equal(TradeStatus.TakeProfitHit, trade.Status);
        Assert.Equal(100.70m, trade.ExitPrice);
        var expectedNet = 100.70m - 100m - 0.1m - 0.1007m;
        Assert.Equal(expectedNet, trade.ProfitLoss);
        Assert.InRange(trade.ProfitLoss!.Value, 0.499m, 0.500m);
    }

    [Fact]
    public void Micro_exit_price_helper_matches_fee_formula()
    {
        // Integration tests cover the stored/OCO threshold; this pins the fee terms.
        var helper = typeof(TradingBot.Services.TradingBotService).GetMethod(
            "MicroTargetExitPrice",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(helper);

        var actual = (decimal)helper!.Invoke(
            null, new object[] { 100m, 0.5m, 0.001m })!;
        var formula = 100m * (1 + 0.001m) * (1 + 0.5m / 100m) /
            (1 - 0.001m);

        Assert.Equal(formula, actual);
        Assert.InRange(actual, 100.70m, 100.71m);
    }

    [Fact]
    public async Task Micro_oco_take_profit_equals_software_exit_price()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        var currentPrice = 100m;
        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPriceCallback = _ => Task.FromResult(currentPrice),
            NormalizeOcoPricesToCents = true,
            MarketOrderFill = new TradeFill(
                "micro-target-entry", 1m, 100.10m, 0m, "USDT"),
            ClosingOrderFill = new TradeFill(
                "micro-target-close", 1m, 100.80m, 0.1008m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(context, broker);

        var trade = await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, 1m,
            strategy.Name, 90m, 150m, signalSource: "MicroTarget (15m)",
            signalPrice: 100m);

        Assert.Equal(100.10m, trade.EntryPrice);
        Assert.Equal(100.80m, trade.TakeProfit);
        Assert.Equal(trade.TakeProfit, broker.LastOcoLimitPrice);

        currentPrice = trade.TakeProfit!.Value - 0.01m;
        Assert.False(await service.CheckStopLossAndTakeProfitAsync());
        Assert.Equal(TradeStatus.Executed, trade.Status);

        currentPrice = trade.TakeProfit.Value;
        Assert.True(await service.CheckStopLossAndTakeProfitAsync());
        Assert.Equal(TradeStatus.TakeProfitHit, trade.Status);
    }

    [Fact]
    public async Task Micro_buy_rejected_when_price_is_0_2_percent_above_signal()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        var broker = new TradingBotTestHelper.TestBroker { CurrentPrice = 100.2m };
        var service = TradingBotTestHelper.CreateTradingService(context, broker);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ExecuteTradeAsync(
                "BTCUSDT", TradeType.Buy, 1m,
                strategy.Name, signalSource: "MicroTarget (15m)",
                signalPrice: 100m));

        Assert.Contains("Price drifted too far from signal", exception.Message);
        Assert.Equal(0, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Ma_cross_buy_accepted_when_price_is_0_2_percent_above_signal()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 100.2m,
            MarketOrderFill = new TradeFill(
                "ma-entry", 1m, 100.2m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(context, broker);

        var trade = await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, 1m,
            signalSource: "MA Crossover (15m)", signalPrice: 100m);

        Assert.Equal(TradeStatus.Executed, trade.Status);
        Assert.Equal(1, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Micro_drift_limit_follows_config_value()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 100.2m,
            MarketOrderFill = new TradeFill(
                "micro-target-entry", 1m, 100.2m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetMaxDriftPercent: 0.25m);

        var trade = await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, 1m,
            strategy.Name, signalSource: "MicroTarget",
            signalPrice: 100m);

        Assert.Equal(TradeStatus.Executed, trade.Status);
        Assert.Equal(1, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Micro_take_profit_ignores_config_target_percent()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 100m,
            NormalizeOcoPricesToCents = true,
            MarketOrderFill = new TradeFill(
                "micro-target-entry", 1m, 100m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetProfitPercent: 10m);

        var trade = await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, 1m,
            strategy.Name, 90m, 150m, signalSource: "MicroTarget (15m)",
            signalPrice: 100m);

        Assert.Equal(100.70m, trade.TakeProfit);
        Assert.Equal(100.70m, broker.LastOcoLimitPrice);
    }

    private static async Task<Strategy> GetMicroTargetStrategyAsync(
        AppDbContext context) =>
        await context.Strategies.SingleAsync(
            item => item.Type == StrategyType.MicroTarget);

    private static Trade CreateOpenMicroTrade(string strategyName) =>
        new()
        {
            Symbol = "BTCUSDT",
            Strategy = strategyName,
            Type = TradeType.Buy,
            EntryPrice = 100m,
            Quantity = 1m,
            TotalValue = 100m,
            StopLoss = 98m,
            Fees = 0.1m,
            TakeProfit = 100.70m,
            Status = TradeStatus.Executed,
            ExecutedAt = DateTime.UtcNow,
            SignalSource = "MicroTarget (15m)"
        };

    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private TestDatabase(SqliteConnection connection, AppDbContext context)
        {
            _connection = connection;
            Context = context;
        }

        public AppDbContext Context { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options;
            var context = new AppDbContext(options);
            await context.Database.EnsureCreatedAsync();
            return new TestDatabase(connection, context);
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
