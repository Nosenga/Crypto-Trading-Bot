using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TradingBot.Core.Interfaces;
using TradingBot.Data;
using TradingBot.Models;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class OcoCloseSafetyTests
{
    [Fact]
    public async Task Close_aborts_market_sell_when_oco_cancel_fails()
    {
        await using var database = await TestDatabase.CreateAsync();
        var trade = await AddOpenTradeAsync(
            database.Context, ocoListId: "oco-list-client-id");
        var broker = new TradingBotTestHelper.TestBroker
        {
            OcoCancellationOutcome = OcoCancellationStatus.FailedOrUnknown,
            OcoCancellationReason = "exchange rejected cancellation"
        };
        var service = TradingBotTestHelper.CreateTradingService(
            database.Context, broker);

        var exception = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => service.CloseTradeAsync(trade.Id));

        Assert.Contains("exchange rejected cancellation", exception.Message);
        Assert.Equal("oco-list-client-id", broker.LastCancelledOcoId);
        Assert.Equal(new[] { "cancel" }, broker.OcoAndCloseCalls);
        Assert.Equal(0, broker.ClosingOrderCalls);
        await database.Context.Entry(trade).ReloadAsync();
        Assert.Equal(TradeStatus.Executed, trade.Status);
        Assert.Equal("oco-list-client-id", trade.OcoListId);
        Assert.Contains("OCO_CANCEL_RETRY:", trade.Notes);
    }

    [Fact]
    public async Task Close_does_not_sell_when_oco_already_filled_on_exchange()
    {
        await using var database = await TestDatabase.CreateAsync();
        var trade = await AddOpenTradeAsync(
            database.Context, ocoListId: "already-filled-oco");
        var broker = new TradingBotTestHelper.TestBroker
        {
            OcoCancellationOutcome =
                OcoCancellationStatus.AlreadyFilledOrExpired,
            OcoCancellationReason = "OCO list is done",
            SyncOpenTradesAction = async context =>
            {
                var reconciledTrade =
                    await context.Trades.SingleAsync(item => item.Id == trade.Id);
                reconciledTrade.ExitPrice = 51_000m;
                reconciledTrade.ProfitLoss = 0.949m;
                reconciledTrade.Fees = 0.051m;
                reconciledTrade.ClosedAt = DateTime.UtcNow;
                reconciledTrade.Status = TradeStatus.Closed;
                await context.SaveChangesAsync();
            }
        };
        var service = TradingBotTestHelper.CreateTradingService(
            database.Context, broker);

        var result = await service.CloseTradeAsync(trade.Id);

        Assert.NotNull(result);
        Assert.Equal(1, broker.SyncOpenTradesCalls);
        Assert.Equal(0, broker.ClosingOrderCalls);
        Assert.Equal(new[] { "cancel", "sync" }, broker.OcoAndCloseCalls);
        Assert.Equal(TradeStatus.Closed, trade.Status);
        Assert.Equal(51_000m, trade.ExitPrice);
        Assert.Equal(0.949m, trade.ProfitLoss);
        Assert.Equal(0.051m, trade.Fees);
    }

    [Fact]
    public async Task Close_proceeds_to_sell_only_after_oco_confirmed_cancelled()
    {
        await using var database = await TestDatabase.CreateAsync();
        var trade = await AddOpenTradeAsync(
            database.Context, ocoListId: "cancelled-oco");
        var broker = new TradingBotTestHelper.TestBroker
        {
            OcoCancellationOutcome = OcoCancellationStatus.Cancelled
        };
        var service = TradingBotTestHelper.CreateTradingService(
            database.Context, broker);

        var result = await service.CloseTradeAsync(trade.Id);

        Assert.NotNull(result);
        Assert.Equal(new[] { "cancel", "sell" }, broker.OcoAndCloseCalls);
        Assert.Equal(1, broker.ClosingOrderCalls);
        Assert.Equal(TradeStatus.Closed, trade.Status);
        Assert.Null(trade.OcoListId);
    }

    [Fact]
    public async Task Stop_loss_retries_on_next_tick_after_aborted_close()
    {
        await using var database = await TestDatabase.CreateAsync();
        var trade = await AddOpenTradeAsync(
            database.Context,
            ocoListId: "retry-oco",
            stopLoss: 49_000m);
        var broker = new TradingBotTestHelper.TestBroker
        {
            CurrentPrice = 48_000m,
            OcoCancellationOutcome = OcoCancellationStatus.FailedOrUnknown,
            OcoCancellationReason = "temporary exchange error"
        };
        var service = TradingBotTestHelper.CreateTradingService(
            database.Context, broker);

        Assert.False(await service.CheckStopLossAndTakeProfitAsync());
        Assert.Equal(TradeStatus.Executed, trade.Status);
        Assert.False(await service.CheckStopLossAndTakeProfitAsync());

        Assert.Equal(new[] { "cancel", "cancel" }, broker.OcoAndCloseCalls);
        Assert.Equal(0, broker.ClosingOrderCalls);
        Assert.Equal(TradeStatus.Executed, trade.Status);
    }

    [Fact]
    public async Task Trade_without_oco_closes_with_existing_behaviour()
    {
        await using var database = await TestDatabase.CreateAsync();
        var trade = await AddOpenTradeAsync(database.Context);
        var broker = new TradingBotTestHelper.TestBroker();
        var service = TradingBotTestHelper.CreateTradingService(
            database.Context, broker);

        var result = await service.CloseTradeAsync(trade.Id);

        Assert.NotNull(result);
        Assert.Empty(broker.OcoAndCloseCalls.Where(call => call == "cancel"));
        Assert.Equal(1, broker.ClosingOrderCalls);
        Assert.Equal(TradeStatus.Closed, trade.Status);
    }

    [Fact]
    public async Task Oco_id_is_read_from_column_not_notes()
    {
        await using var database = await TestDatabase.CreateAsync();
        var trade = await AddOpenTradeAsync(
            database.Context,
            ocoListId: "column-oco-id",
            notes: "historical OCO_CLIENT:notes-oco-id");
        var broker = new TradingBotTestHelper.TestBroker();
        var service = TradingBotTestHelper.CreateTradingService(
            database.Context, broker);

        await service.CloseTradeAsync(trade.Id);

        Assert.Equal("column-oco-id", broker.LastCancelledOcoId);
        Assert.Equal(new[] { "cancel", "sell" }, broker.OcoAndCloseCalls);
    }

    [Fact]
    public async Task Notes_without_marker_does_not_prevent_cancel_when_column_is_set()
    {
        await using var database = await TestDatabase.CreateAsync();
        var trade = await AddOpenTradeAsync(
            database.Context, ocoListId: "column-only-oco-id", notes: "plain note");
        var broker = new TradingBotTestHelper.TestBroker();
        var service = TradingBotTestHelper.CreateTradingService(
            database.Context, broker);

        await service.CloseTradeAsync(trade.Id);

        Assert.Equal("column-only-oco-id", broker.LastCancelledOcoId);
        Assert.Equal(new[] { "cancel", "sell" }, broker.OcoAndCloseCalls);
    }

    [Fact]
    public async Task Migration_backfills_oco_list_id_from_notes_for_existing_trades()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        var migrator = context.GetService<IMigrator>();

        await migrator.MigrateAsync("20261207081544_AddStrategyPauseState");
        var historicalNotes =
            "test-order | OCO_CLIENT:legacy-list-77 | more audit";
        var trade = CreateTrade(notes: historicalNotes);
        context.Trades.Add(trade);
        await context.SaveChangesAsync();

        await migrator.MigrateAsync("20261207095702_BackfillOcoListIdFromNotes");
        context.ChangeTracker.Clear();

        var persistedTrade = await context.Trades.SingleAsync();
        Assert.Equal("legacy-list-77", persistedTrade.OcoListId);
        Assert.Equal(historicalNotes, persistedTrade.Notes);
    }

    [Fact]
    public async Task Migration_leaves_notes_unchanged_and_deletes_no_trades()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        var migrator = context.GetService<IMigrator>();

        await migrator.MigrateAsync("20261207081544_AddStrategyPauseState");
        var trades = new[]
        {
            CreateTrade(notes: "test-order | OCO_CLIENT:legacy-id | audit"),
            CreateTrade(ocoListId: "existing-column-id",
                notes: "audit OCO_CLIENT:do-not-overwrite"),
            CreateTrade(notes: "notes without an OCO marker"),
            CreateTrade(notes: "audit OCO_REARM_PENDING:pending-id"),
            CreateTrade(notes: "OCO_CLIENT:no-space-id|suffix")
        };
        context.Trades.AddRange(trades);
        await context.SaveChangesAsync();
        var originalNotes = trades.ToDictionary(
            trade => trade.Id, trade => trade.Notes);
        var countBefore = await context.Trades.CountAsync();

        await migrator.MigrateAsync("20261207095702_BackfillOcoListIdFromNotes");
        context.ChangeTracker.Clear();
        var persistedTrades = await context.Trades
            .OrderBy(trade => trade.Id)
            .ToListAsync();

        Assert.Equal(countBefore, persistedTrades.Count);
        Assert.Equal(4, persistedTrades.Count(trade =>
            trade.OcoListId != null));
        Assert.Equal("existing-column-id",
            persistedTrades.Single(trade =>
                trade.Notes == "audit OCO_CLIENT:do-not-overwrite").OcoListId);
        Assert.Equal("pending-id",
            persistedTrades.Single(trade =>
                trade.Notes == "audit OCO_REARM_PENDING:pending-id").OcoListId);
        Assert.Equal("no-space-id",
            persistedTrades.Single(trade =>
                trade.Notes == "OCO_CLIENT:no-space-id|suffix").OcoListId);
        Assert.Null(persistedTrades.Single(trade =>
            trade.Notes == "notes without an OCO marker").OcoListId);
        foreach (var persistedTrade in persistedTrades)
            Assert.Equal(originalNotes[persistedTrade.Id], persistedTrade.Notes);
    }

    private static async Task<Trade> AddOpenTradeAsync(
        AppDbContext context,
        string? ocoListId = null,
        decimal? stopLoss = null,
        string? notes = "test-order")
    {
        await context.Database.EnsureCreatedAsync();
        var trade = new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 50_000m,
            Quantity = 0.001m,
            TotalValue = 50m,
            StopLoss = stopLoss,
            Status = TradeStatus.Executed,
            ExecutedAt = DateTime.UtcNow,
            OcoListId = ocoListId,
            Notes = notes
        };
        context.Trades.Add(trade);
        await context.SaveChangesAsync();
        return trade;
    }

    private static Trade CreateTrade(
        string? ocoListId = null, string? notes = null) =>
        new()
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 50_000m,
            Quantity = 0.001m,
            TotalValue = 50m,
            Status = TradeStatus.Executed,
            ExecutedAt = DateTime.UtcNow,
            OcoListId = ocoListId,
            Notes = notes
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
            return new TestDatabase(connection, context);
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
