using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Data.Common;
using TradingBot.Controllers;
using TradingBot.Data;
using TradingBot.Models;
using TradingBot.Services;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class DailyCapAndPauseTests
{
    [Fact]
    public async Task Micro_cap_counts_trades_in_rolling_24_hours_not_calendar_day()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        var now = new DateTime(2026, 12, 7, 0, 30, 0, DateTimeKind.Utc);
        var yesterdayAt2330 = now.Date.AddDays(-1)
            .AddHours(23).AddMinutes(30);
        context.Trades.Add(CreateMicroTrade(
            strategy, TradeStatus.Closed, yesterdayAt2330));
        await context.SaveChangesAsync();

        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 50_000m,
            MarketOrderFill = new TradeFill(
                "micro-entry", 0.001m, 50_000m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetMaxDailyTrades: 1);
        var countMethod = typeof(TradingBotService).GetMethod(
            "CountRecentMicroTargetTradesAsync",
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(countMethod);

        var countTask = Assert.IsType<Task<int>>(countMethod!.Invoke(
            service, new object[] { strategy.Id, now }));

        Assert.Equal(1, await countTask);
        Assert.Equal(0, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Trade_strategy_id_migration_backfills_unique_strategy_name()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        var migrator = context.GetService<IMigrator>();

        await migrator.MigrateAsync("20261207065015_AddMicroTargetStrategy");
        await context.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Trades"
                ("Symbol", "Type", "OrderType", "EntryPrice", "Quantity",
                 "Fees", "Status", "Strategy", "CreatedAt", "Confidence")
            VALUES
                ('BTCUSDT', 0, 0, 50000, 0.001, 0, 2,
                 'Micro-Target Scalper', '2026-12-07 00:00:00', 80),
                ('BTCUSDT', 0, 0, 50000, 0.001, 0, 2,
                 'Removed Strategy', '2026-12-07 00:00:00', 80);
            """);

        await using var unmatchedBeforeCommand = connection.CreateCommand();
        unmatchedBeforeCommand.CommandText =
            """
            SELECT COUNT(*)
            FROM "Trades" trade
            WHERE trade."Strategy" IS NOT NULL
                AND (
                    SELECT COUNT(*)
                    FROM "Strategies" strategy
                    WHERE strategy."Name" = trade."Strategy") != 1;
            """;
        var unmatchedBefore = Convert.ToInt32(
            await unmatchedBeforeCommand.ExecuteScalarAsync());

        await migrator.MigrateAsync("20261207081310_AddTradeStrategyId");

        var persistedTrades = await context.Trades.AsNoTracking().ToListAsync();
        var microTargetStrategy = await ReadMicroTargetStrategyIdAsync(connection);
        Assert.Equal(microTargetStrategy,
            persistedTrades.Single(trade =>
                trade.Strategy == "Micro-Target Scalper").StrategyId);
        Assert.Null(persistedTrades.Single(trade =>
            trade.Strategy == "Removed Strategy").StrategyId);

        await using var unmatchedAfterCommand = connection.CreateCommand();
        unmatchedAfterCommand.CommandText =
            """
            SELECT COUNT(*)
            FROM "Trades"
            WHERE "Strategy" IS NOT NULL AND "StrategyId" IS NULL;
            """;
        var unmatchedAfter = Convert.ToInt32(
            await unmatchedAfterCommand.ExecuteScalarAsync());
        Assert.Equal(1, unmatchedBefore);
        Assert.Equal(unmatchedBefore, unmatchedAfter);
    }

    [Fact]
    public async Task Micro_cap_stops_at_max_daily_trades()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        for (var index = 0; index < 5; index++)
        {
            context.Trades.Add(CreateMicroTrade(
                strategy, TradeStatus.Closed, DateTime.UtcNow.AddHours(-index)));
        }
        await context.SaveChangesAsync();

        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 50_000m,
            MarketOrderFill = new TradeFill(
                "micro-entry", 0.001m, 50_000m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetMaxDailyTrades: 5);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ExecuteMicroBuyAsync(service, strategy.Name));

        Assert.Contains("daily trade cap", exception.Message);
        Assert.Equal(0, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Micro_cap_ignores_cancelled_trades()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        context.Trades.Add(CreateMicroTrade(
            strategy, TradeStatus.Cancelled, DateTime.UtcNow));
        await context.SaveChangesAsync();

        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 50_000m,
            MarketOrderFill = new TradeFill(
                "micro-entry", 0.001m, 50_000m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetMaxDailyTrades: 1);

        var trade = await ExecuteMicroBuyAsync(service, strategy.Name);

        Assert.Equal(TradeStatus.Executed, trade.Status);
        Assert.Equal(1, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Manual_micro_trade_is_not_limited_by_signal_trade_cap()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        context.Trades.Add(CreateMicroTrade(
            strategy, TradeStatus.Closed, DateTime.UtcNow));
        await context.SaveChangesAsync();

        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 50_000m,
            MarketOrderFill = new TradeFill(
                "manual-entry", 0.001m, 50_000m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetMaxDailyTrades: 1);

        var trade = await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, 0.001m, strategy.Name);

        Assert.Equal(TradeStatus.Executed, trade.Status);
        Assert.Equal(1, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Micro_cap_is_keyed_on_strategy_id_so_rename_does_not_reset_it()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        context.Trades.Add(CreateMicroTrade(
            strategy, TradeStatus.Closed, DateTime.UtcNow));
        strategy.Name = "Renamed MicroTarget";
        var blockedSignal = CreateMicroSignal(SignalType.Buy);
        context.Signals.Add(blockedSignal);
        await context.SaveChangesAsync();

        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 50_000m,
            MarketOrderFill = new TradeFill(
                "micro-entry", 0.001m, 50_000m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetMaxDailyTrades: 1);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ExecuteMicroBuyAsync(service, strategy.Name));

        Assert.Contains("daily trade cap", exception.Message);
        Assert.Equal(0, broker.MarketOrderCalls);
        Assert.Equal("MicroTarget daily cap reached.",
            blockedSignal.RejectionReason);
    }

    [Fact]
    public async Task Micro_cap_holds_under_concurrent_entries()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        for (var index = 0; index < 4; index++)
        {
            context.Trades.Add(CreateMicroTrade(
                strategy, TradeStatus.Closed, DateTime.UtcNow.AddHours(-index)));
        }
        await context.SaveChangesAsync();

        var orderStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOrder = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 50_000m,
            MarketOrderFill = new TradeFill(
                "micro-entry", 0.001m, 50_000m, 0m, "USDT"),
            BeforeMarketOrder = async () =>
            {
                orderStarted.TrySetResult(true);
                await releaseOrder.Task;
            }
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetMaxDailyTrades: 5);

        var firstEntry = ExecuteMicroBuyAsync(service, strategy.Name);
        await orderStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var pendingTrade = await context.Trades.SingleAsync(
            trade => trade.Status == TradeStatus.Pending);
        Assert.Equal(strategy.Id, pendingTrade.StrategyId);

        var secondEntry = ExecuteMicroBuyAsync(service, strategy.Name);

        releaseOrder.SetResult(true);
        var firstTrade = await firstEntry;
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await secondEntry);

        Assert.Equal(TradeStatus.Executed, firstTrade.Status);
        Assert.Contains("daily trade cap", exception.Message);
        Assert.Equal(1, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Micro_cap_rejects_entry_started_after_previous_entry_completes()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        for (var index = 0; index < 4; index++)
        {
            context.Trades.Add(CreateMicroTrade(
                strategy, TradeStatus.Closed, DateTime.UtcNow.AddHours(-index)));
        }
        await context.SaveChangesAsync();

        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 50_000m,
            MarketOrderFill = new TradeFill(
                "micro-entry", 0.001m, 50_000m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetMaxDailyTrades: 5);

        var firstTrade = await ExecuteMicroBuyAsync(service, strategy.Name);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ExecuteMicroBuyAsync(service, strategy.Name));

        Assert.Equal(TradeStatus.Executed, firstTrade.Status);
        Assert.Contains("daily trade cap", exception.Message);
        Assert.Equal(1, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Manual_toggle_pause_is_not_resumed_by_regime_worker()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await context.Strategies.SingleAsync(
            item => item.Type == StrategyType.RSI);
        var controller = new StrategyController(context);

        await controller.ToggleStatus(strategy.Id);
        await UpdateRegimeAsync(context, "Ranging");

        Assert.Equal(StrategyStatus.Paused, strategy.Status);
        Assert.Equal(StrategyPauseSource.Manual, strategy.PausedBy);
    }

    [Fact]
    public async Task Regime_pause_is_resumed_by_regime_worker_when_trend_returns()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await context.Strategies.SingleAsync(
            item => item.Type == StrategyType.RSI);

        await UpdateRegimeAsync(context, "Trending");
        Assert.Equal(StrategyStatus.Paused, strategy.Status);
        Assert.Equal(StrategyPauseSource.Regime, strategy.PausedBy);

        await UpdateRegimeAsync(context, "Ranging");

        Assert.Equal(StrategyStatus.Active, strategy.Status);
        Assert.Equal(StrategyPauseSource.None, strategy.PausedBy);
    }

    [Fact]
    public async Task Regime_worker_skips_strategy_on_concurrency_conflict_without_crashing()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var blockedStrategy = await context.Strategies.SingleAsync(
            item => item.Type == StrategyType.RSI);
        blockedStrategy.Status = StrategyStatus.Paused;
        blockedStrategy.PausedBy = StrategyPauseSource.Regime;
        var nextStrategy = new Strategy
        {
            Name = "Second RSI",
            Type = StrategyType.RSI,
            Symbol = "BTCUSDT",
            Status = StrategyStatus.Paused,
            PausedBy = StrategyPauseSource.Regime
        };
        context.Strategies.Add(nextStrategy);
        await context.SaveChangesAsync();

        await context.Database.ExecuteSqlRawAsync(
            $"CREATE TRIGGER IgnoreStrategyUpdate BEFORE UPDATE ON Strategies " +
            $"WHEN OLD.Id = {blockedStrategy.Id} BEGIN SELECT RAISE(IGNORE); END;");

        await UpdateRegimeAsync(context, "Ranging");

        context.ChangeTracker.Clear();
        var persistedBlockedStrategy = await context.Strategies.SingleAsync(
            item => item.Id == blockedStrategy.Id);
        var persistedNextStrategy = await context.Strategies.SingleAsync(
            item => item.Id == nextStrategy.Id);
        Assert.Equal(StrategyStatus.Paused, persistedBlockedStrategy.Status);
        Assert.Equal(StrategyPauseSource.Regime, persistedBlockedStrategy.PausedBy);
        Assert.Equal(StrategyStatus.Active, persistedNextStrategy.Status);
        Assert.Equal(StrategyPauseSource.None, persistedNextStrategy.PausedBy);
    }

    [Fact]
    public async Task Regime_paused_strategy_with_open_trade_still_closes_on_sell_signal()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        strategy.Status = StrategyStatus.Paused;
        strategy.PausedBy = StrategyPauseSource.Regime;
        context.Trades.Add(CreateMicroTrade(
            strategy, TradeStatus.Executed, DateTime.UtcNow));
        context.Signals.Add(CreateMicroSignal(SignalType.Sell));
        await context.SaveChangesAsync();

        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 50_000m,
            ClosingOrderFill = new TradeFill(
                "micro-exit", 0.001m, 50_000m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetEnabled: true,
            microTargetMaxDailyTrades: 0);

        var actions = await service.RunAutoTradingCycleAsync();

        Assert.Equal(1, actions);
        Assert.Equal(TradeStatus.Closed,
            (await context.Trades.SingleAsync()).Status);
        Assert.Equal(1, broker.ClosingOrderCalls);
    }

    [Fact]
    public async Task Paused_strategy_with_no_open_trade_opens_no_new_position()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        strategy.Status = StrategyStatus.Paused;
        strategy.PausedBy = StrategyPauseSource.Manual;
        context.Signals.Add(CreateMicroSignal(SignalType.Buy));
        await context.SaveChangesAsync();

        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 50_000m,
            MarketOrderFill = new TradeFill(
                "micro-entry", 0.001m, 50_000m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetEnabled: true);

        var actions = await service.RunAutoTradingCycleAsync();

        Assert.Equal(0, actions);
        Assert.Equal(0, broker.MarketOrderCalls);
        Assert.Empty(await context.Trades.ToListAsync());
    }

    [Fact]
    public async Task Paused_strategy_skips_daily_cap_check()
    {
        var interceptor = new TradeCountCommandInterceptor();
        await using var database = await TestDatabase.CreateAsync(interceptor);
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        strategy.Status = StrategyStatus.Paused;
        strategy.PausedBy = StrategyPauseSource.Regime;
        context.Trades.Add(CreateMicroTrade(
            strategy, TradeStatus.Executed, DateTime.UtcNow));
        context.Signals.Add(CreateMicroSignal(SignalType.Sell));
        await context.SaveChangesAsync();

        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 50_000m,
            ClosingOrderFill = new TradeFill(
                "micro-exit", 0.001m, 50_000m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetEnabled: true,
            microTargetMaxDailyTrades: 0);

        await service.RunAutoTradingCycleAsync();

        Assert.Equal(0, interceptor.TradeCountQueries);
        Assert.Equal(1, broker.ClosingOrderCalls);
    }

    [Fact]
    public async Task Strategy_status_change_during_cycle_blocks_new_buy()
    {
        var databaseName = $"StatusChange-{Guid.NewGuid():N}";
        var connectionString =
            $"Data Source={databaseName};Mode=Memory;Cache=Shared";
        var interceptor = new TradeCountCommandInterceptor(async () =>
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connectionString)
                .Options;
            await using var concurrentContext = new AppDbContext(options);
            var strategy = await GetMicroTargetStrategyAsync(concurrentContext);
            strategy.Status = StrategyStatus.Paused;
            strategy.PausedBy = StrategyPauseSource.Manual;
            await concurrentContext.SaveChangesAsync();
        });
        await using var database = await TestDatabase.CreateAsync(
            interceptor, connectionString);
        var context = database.Context;
        var strategy = await GetMicroTargetStrategyAsync(context);
        context.Signals.Add(CreateMicroSignal(SignalType.Buy));
        await context.SaveChangesAsync();

        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 50_000m,
            MarketOrderFill = new TradeFill(
                "micro-entry", 0.001m, 50_000m, 0m, "USDT")
        };
        var service = TradingBotTestHelper.CreateTradingService(
            context, broker, microTargetEnabled: true);

        await service.RunAutoTradingCycleAsync();

        context.ChangeTracker.Clear();
        Assert.Equal(StrategyStatus.Paused,
            (await context.Strategies.SingleAsync(item => item.Id == strategy.Id)).Status);
        Assert.Equal(StrategyPauseSource.Manual,
            (await context.Strategies.SingleAsync(item => item.Id == strategy.Id)).PausedBy);
        Assert.Equal(0, broker.MarketOrderCalls);
        Assert.Empty(await context.Trades.ToListAsync());
    }

    private static async Task<Trade> ExecuteMicroBuyAsync(
        TradingBot.Services.TradingBotService service,
        string strategyName) =>
        await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, 0.001m,
            strategyName, signalSource: "MicroTarget (15m)",
            signalPrice: 50_000m);

    private static async Task<Strategy> GetMicroTargetStrategyAsync(
        AppDbContext context) =>
        await context.Strategies.SingleAsync(
            item => item.Type == StrategyType.MicroTarget);

    private static async Task<int> ReadMicroTargetStrategyIdAsync(
        SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT Id FROM Strategies WHERE Name = 'Micro-Target Scalper'";
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static Signal CreateMicroSignal(SignalType type) =>
        new()
        {
            Symbol = "BTCUSDT",
            Type = type,
            Price = 50_000m,
            Source = "MicroTarget (15m)",
            CandleTimestamp = DateTime.UtcNow,
            GeneratedAt = DateTime.UtcNow
        };

    private static async Task UpdateRegimeAsync(
        AppDbContext context, string regime)
    {
        var worker = new RegimeManagerWorker(
            new ServiceCollection().BuildServiceProvider(),
            NullLogger<RegimeManagerWorker>.Instance);
        var updateMethod = typeof(RegimeManagerWorker).GetMethod(
            "UpdateStrategiesAsync",
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(updateMethod);

        var task = (Task)updateMethod!.Invoke(
            worker,
            new object[]
            {
                "BTCUSDT",
                new TestSignalService(regime),
                context,
                CancellationToken.None
            })!;
        await task;
    }

    private sealed class TestSignalService(string regime) : ISignalService
    {
        public Task<List<Signal>> GenerateSignalsAsync(string symbol) =>
            Task.FromResult(new List<Signal>());

        public Task<string> GetMarketRegimeAsync(string symbol) =>
            Task.FromResult(regime);

        public Task<List<Signal>> GetActiveSignalsAsync() =>
            Task.FromResult(new List<Signal>());

        public Task<List<Signal>> GetSignalHistoryAsync(int count = 50) =>
            Task.FromResult(new List<Signal>());

        public Task<Signal?> GetLatestSignalAsync(string symbol) =>
            Task.FromResult<Signal?>(null);
    }

    private static Trade CreateMicroTrade(
        Strategy strategy, TradeStatus status, DateTime timestamp) =>
        new()
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 50_000m,
            Quantity = 0.001m,
            TotalValue = 50m,
            Status = status,
            Strategy = strategy.Name,
            StrategyId = strategy.Id,
            CreatedAt = timestamp,
            ExecutedAt = timestamp,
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

        public static async Task<TestDatabase> CreateAsync(
            DbCommandInterceptor? interceptor = null,
            string? connectionString = null)
        {
            connectionString ??=
                $"Data Source=DailyCapPause-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();
            var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection);
            if (interceptor is not null)
                optionsBuilder.AddInterceptors(interceptor);
            var options = optionsBuilder.Options;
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

    private sealed class TradeCountCommandInterceptor(
        Func<Task>? beforeFirstTradeCount = null) : DbCommandInterceptor
    {
        private int _beforeHookCalled;

        public int TradeCountQueries { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(
                    "COUNT(", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains(
                    "Trades", StringComparison.OrdinalIgnoreCase))
            {
                TradeCountQueries++;
                if (beforeFirstTradeCount is not null &&
                    Interlocked.Exchange(ref _beforeHookCalled, 1) == 0)
                {
                    await beforeFirstTradeCount();
                }
            }

            return result;
        }
    }
}
