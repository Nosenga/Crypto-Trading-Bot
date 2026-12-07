using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using TradingBot.Core.Interfaces;
using TradingBot.Controllers;
using TradingBot.Data;
using TradingBot.Models;
using TradingBot.Services;
using Xunit;
using static Trading_Bot_Website.Tests.TradingBotTestHelper;

namespace Trading_Bot_Website.Tests;

public sealed class ReconciliationGateTests
{
    [Fact]
    public async Task Paper_mode_opens_gate_without_exchange_call()
    {
        var gate = new ReconciliationGate();
        var exchangeCalls = 0;

        await gate.RunStartupAsync(false, () =>
        {
            exchangeCalls++;
            return Task.CompletedTask;
        }, NullLogger.Instance);

        Assert.Equal(ReconciliationState.Reconciled, gate.GetState());
        Assert.Equal(0, exchangeCalls);
    }

    [Fact]
    public async Task Live_reconciliation_success_opens_gate()
    {
        var gate = new ReconciliationGate();

        var result = await gate.RunStartupAsync(
            true, () => Task.CompletedTask, NullLogger.Instance);

        Assert.True(result);
        Assert.True(gate.IsOpen);
    }

    [Fact]
    public async Task Rate_limit_at_startup_does_not_crash_and_keeps_gate_closed()
    {
        var gate = new ReconciliationGate();

        var result = await gate.RunStartupAsync(
            true,
            () => Task.FromException(new BinanceRateLimitedException(
                "rate limited", TimeSpan.FromSeconds(30))),
            NullLogger.Instance);

        Assert.False(result);
        Assert.Equal(ReconciliationState.Failed, gate.GetState());
    }

    [Fact]
    public async Task General_failure_at_startup_does_not_crash_and_keeps_gate_closed()
    {
        var gate = new ReconciliationGate();

        var result = await gate.RunStartupAsync(
            true,
            () => Task.FromException(new InvalidOperationException("failed")),
            NullLogger.Instance);

        Assert.False(result);
        Assert.Equal(ReconciliationState.Failed, gate.GetState());
    }

    [Fact]
    public async Task Closed_gate_refuses_new_buy_but_allows_exit()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var gate = new ReconciliationGate();
        gate.MarkFailed();
        var broker = new TestBroker();
        var service = CreateService(context, broker, gate);

        var buyError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ExecuteTradeAsync("BTCUSDT", TradeType.Buy, 0.001m));
        Assert.Contains("reconciliation", buyError.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, broker.MarketOrderCalls);

        var strategy = await context.Strategies
            .FirstAsync(item => item.Type == StrategyType.RSI);
        strategy.Status = StrategyStatus.Active;
        strategy.Symbol = "BTCUSDT";
        context.Signals.Add(new Signal
        {
            Symbol = "BTCUSDT",
            Source = "RSI",
            Type = SignalType.Buy,
            Price = 50_000m,
            GeneratedAt = DateTime.UtcNow
        });
        var openTrade = new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 50_000m,
            Quantity = 0.001m,
            Fees = 0m,
            Status = TradeStatus.Executed
        };
        context.Trades.Add(openTrade);
        await context.SaveChangesAsync();

        await service.RunAutoTradingCycleAsync();
        Assert.Equal(0, broker.MarketOrderCalls);
        Assert.Contains("reconciliation",
            (await context.Signals.SingleAsync()).RejectionReason,
            StringComparison.OrdinalIgnoreCase);

        var closed = await service.CloseTradeAsync(openTrade.Id);
        Assert.NotNull(closed);
        Assert.Equal(TradeStatus.Closed, closed!.Status);
        Assert.Equal(1, broker.ClosingOrderCalls);
    }

    [Fact]
    public async Task Background_retry_opens_gate_after_later_success()
    {
        var gate = new ReconciliationGate();
        gate.MarkFailed();
        var attempts = 0;
        var worker = new ReconciliationRetryWorker(
            gate,
            _ =>
            {
                attempts++;
                return Task.CompletedTask;
            },
            NullLogger<ReconciliationRetryWorker>.Instance,
            new BinanceBackoffGate(),
            TimeSpan.FromMilliseconds(1));

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => gate.IsOpen);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        Assert.Equal(1, attempts);
    }

    [Fact]
    public void Partial_fill_rearm_skips_imported_row()
    {
        var imported = CreateImportedTrade();
        imported.Notes += " | IMPORTED_UNVERIFIED";

        Assert.False(ExchangePositionImporter.ShouldRearm(imported));
    }

    [Fact]
    public void Sync_does_not_rearm_imported_row()
    {
        var imported = CreateImportedTrade();
        imported.Notes += " | IMPORTED_UNVERIFIED";
        var requests = new List<(Trade Trade, string ClientOrderId)>();

        Assert.True(ExchangePositionImporter.IsImportedUnverified(imported));
        Assert.False(ExchangePositionImporter.TryQueueRearm(
            imported, "replacement-oco", requests));
        Assert.Empty(requests);
    }

    [Fact]
    public async Task Imported_row_is_excluded_from_daily_cap_and_win_rate()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await context.Strategies
            .FirstAsync(item => item.Type == StrategyType.MicroTarget);
        var imported = CreateImportedTrade();
        imported.Notes += " | IMPORTED_UNVERIFIED";
        imported.Status = TradeStatus.Closed;
        imported.Strategy = strategy.Name;
        imported.StrategyId = strategy.Id;
        imported.ClosedAt = DateTime.UtcNow;
        imported.ProfitLoss = 100m;
        context.Trades.Add(imported);
        context.Trades.Add(new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 50_000m,
            ExitPrice = 49_000m,
            Quantity = 0.001m,
            Fees = 0m,
            Status = TradeStatus.Closed,
            Strategy = strategy.Name,
            StrategyId = strategy.Id,
            ClosedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow.AddDays(-2),
            ProfitLoss = -1m
        });
        await context.SaveChangesAsync();

        var broker = new TestBroker();
        var service = CreateService(context, broker,
            new ReconciliationGate(ReconciliationState.Reconciled),
            microTargetMaxDailyTrades: 1);
        var tradeCountMethod = typeof(TradingBotService).GetMethod(
            "CountRecentMicroTargetTradesAsync",
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(tradeCountMethod);
        var countTask = Assert.IsType<Task<int>>(tradeCountMethod!.Invoke(
            service, new object[] { strategy.Id, DateTime.UtcNow }));

        Assert.Equal(0, await countTask);
        var stats = await service.GetDashboardStatsAsync();
        Assert.Equal(0d, (double)stats["WinRate"]);
        Assert.Single((List<Trade>)stats["RecentTrades"]);
    }

    [Fact]
    public async Task Imported_position_is_inserted_as_executed_with_no_strategy()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var candidate = CreateImportedTrade();
        candidate.Strategy = null;
        candidate.StrategyId = null;

        await ExchangePositionImporter.ImportAsync(
            context,
            () => Task.FromResult(new List<Trade> { candidate }),
            NullLogger.Instance);

        var imported = await context.Trades.SingleAsync();
        Assert.Equal(TradeStatus.Executed, imported.Status);
        Assert.Null(imported.Strategy);
        Assert.Null(imported.StrategyId);
        Assert.Equal("Imported", imported.SignalSource);
        Assert.Contains("IMPORTED_UNVERIFIED", imported.Notes);
        Assert.Contains("estimated", imported.Notes);
    }

    [Fact]
    public async Task Reconciliation_is_idempotent_across_two_passes()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;

        for (var pass = 0; pass < 2; pass++)
        {
            await ExchangePositionImporter.ImportAsync(
                context,
                () => Task.FromResult(new List<Trade> { CreateImportedTrade() }),
                NullLogger.Instance);
        }

        Assert.Equal(1, await context.Trades.CountAsync());
    }

    [Fact]
    public async Task Operator_verification_saves_entry_and_clears_import_marker()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var imported = CreateImportedTrade();
        imported.Notes += " | IMPORTED_UNVERIFIED";
        context.Trades.Add(imported);
        await context.SaveChangesAsync();

        var controller = CreateTradingController(context);

        await controller.VerifyImport(imported.Id, 49_500m);

        Assert.Equal(49_500m, imported.EntryPrice);
        Assert.Equal(49.5m, imported.TotalValue);
        Assert.False(ExchangePositionImporter.IsImportedUnverified(imported));
    }

    [Fact]
    public async Task Verify_import_rejects_zero_entry_price()
    {
        await using var database = await TestDatabase.CreateAsync();
        var imported = CreateImportedTrade();
        imported.Notes += " | IMPORTED_UNVERIFIED";
        database.Context.Trades.Add(imported);
        await database.Context.SaveChangesAsync();
        var service = CreateService(
            database.Context, new TestBroker(),
            new ReconciliationGate(ReconciliationState.Reconciled));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.VerifyImportedTradeAsync(imported.Id, 0m));

        Assert.Equal("Entry price must be greater than zero.", exception.Message);
        Assert.True(ExchangePositionImporter.IsImportedUnverified(imported));
    }

    [Fact]
    public async Task Verify_import_rejects_blank_entry_price()
    {
        await using var database = await TestDatabase.CreateAsync();
        var imported = CreateImportedTrade();
        imported.Notes += " | IMPORTED_UNVERIFIED";
        database.Context.Trades.Add(imported);
        await database.Context.SaveChangesAsync();
        var controller = CreateTradingController(database.Context);
        controller.ModelState.AddModelError("entryPrice", "Invalid decimal.");

        var result = await controller.VerifyImport(imported.Id, 0m);

        Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(
            "Entry price must be greater than zero.",
            controller.TempData["Error"]);
        Assert.True(ExchangePositionImporter.IsImportedUnverified(imported));
    }

    [Fact]
    public async Task Verify_import_rejects_non_imported_trade()
    {
        await using var database = await TestDatabase.CreateAsync();
        var trade = CreateImportedTrade();
        database.Context.Trades.Add(trade);
        await database.Context.SaveChangesAsync();
        var service = CreateService(
            database.Context, new TestBroker(),
            new ReconciliationGate(ReconciliationState.Reconciled));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.VerifyImportedTradeAsync(trade.Id, 49_500m));

        Assert.Equal("Trade is not an imported position.", exception.Message);
    }

    [Fact]
    public async Task Verify_import_rejects_already_verified_trade()
    {
        await using var database = await TestDatabase.CreateAsync();
        var imported = CreateImportedTrade();
        imported.Notes += " | IMPORTED_UNVERIFIED";
        database.Context.Trades.Add(imported);
        await database.Context.SaveChangesAsync();
        var service = CreateService(
            database.Context, new TestBroker(),
            new ReconciliationGate(ReconciliationState.Reconciled));

        var verified =
            await service.VerifyImportedTradeAsync(imported.Id, 100m);
        var firstTotalValue = verified.TotalValue;

        Assert.NotNull(verified.Notes);
        Assert.DoesNotContain("IMPORTED_UNVERIFIED", verified.Notes);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.VerifyImportedTradeAsync(imported.Id, 200m));

        Assert.Equal(100m, verified.EntryPrice);
        Assert.Equal(firstTotalValue, verified.TotalValue);
    }

    private static Trade CreateImportedTrade() => new()
    {
        Symbol = "BTCUSDT",
        Type = TradeType.Buy,
        EntryPrice = 50_000m,
        Quantity = 0.001m,
        TotalValue = 50m,
        StopLoss = 49_000m,
        TakeProfit = 51_000m,
        Fees = 0m,
        Status = TradeStatus.Executed,
        OcoListId = "TB-existing-oco",
        Notes = "Binance OCO 101; entry price estimated at reconciliation",
        ExecutedAt = DateTime.UtcNow
    };

    private static TradingBotService CreateService(
        AppDbContext context,
        TestBroker broker,
        ReconciliationGate gate,
        int? microTargetMaxDailyTrades = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["TradingBot:MaxPositionSize"] = "1000",
            ["TradingBot:MaxOpenPositions"] = "10",
            ["TradingBot:AllowedSymbols:0"] = "BTCUSDT",
            ["TradingBot:MicroTargetMode:Enabled"] = "true"
        };
        if (microTargetMaxDailyTrades.HasValue)
            settings["TradingBot:MicroTargetMode:MaxDailyTrades"] =
                microTargetMaxDailyTrades.Value.ToString();

        return new TradingBotService(
            context,
            new TestMarketDataService(),
            broker,
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            NullLogger<TradingBotService>.Instance,
            new TestSafetyService { IsArmed = true },
            gate);
    }

    private static TradingController CreateTradingController(
        AppDbContext context) =>
        new(
            CreateService(
                context, new TestBroker(),
                new ReconciliationGate(ReconciliationState.Reconciled)),
            new TestMarketDataService(),
            new ConfigurationBuilder().Build())
        {
            TempData = new TempDataDictionary(
                new DefaultHttpContext(), new TestTempDataProvider())
        };

    private static async Task WaitUntilAsync(
        Func<bool> condition, int timeoutMilliseconds = 5000)
    {
        var stopAt = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
        while (!condition())
        {
            if (DateTime.UtcNow >= stopAt)
                throw new TimeoutException("Condition was not reached in time.");
            await Task.Delay(1);
        }
    }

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
            var context = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseSqlite(connection)
                    .Options);
            await context.Database.EnsureCreatedAsync();
            return new TestDatabase(connection, context);
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class TestTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) =>
            new Dictionary<string, object>();

        public void SaveTempData(
            HttpContext context, IDictionary<string, object> values)
        {
        }
    }
}
