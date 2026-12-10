using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TradingBot.Data;
using TradingBot.Models;
using Xunit;
using static Trading_Bot_Website.Tests.TradingBotTestHelper;

namespace Trading_Bot_Website.Tests;

// Item P6: round the post-fee quantity to the exchange step, count
// base-asset fees once, and record why an emergency close happened.
public sealed class QuantityRoundingTests
{
    // Trade #6 (Testnet, 2026-12-10) figures.
    private const decimal EntryPrice = 48688.94m;
    private const decimal ExecutedQuantity = 0.00205m;
    private const decimal BtcFee = 0.00000205m;
    private const decimal StepSize = 0.00001m;
    private const decimal StopLoss = 47746.58m;
    private const decimal TakeProfit = 49030.34m;

    [Fact]
    public async Task Base_asset_fee_entry_rounds_quantity_records_dust_and_places_oco()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var startingBalance = (await context.Portfolio.SingleAsync()).CurrentBalance;
        var broker = CreateBtcFeeBroker();
        var service = CreateTradingService(context, broker);

        var trade = await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, ExecutedQuantity,
            stopLoss: StopLoss, takeProfit: TakeProfit);

        Assert.Equal(TradeStatus.Executed, trade.Status);
        Assert.Equal(0.00204m, trade.Quantity);
        Assert.Contains("DUST_QTY=0.00000795", trade.Notes);
        Assert.Equal(1, broker.OcoCalls);
        Assert.Equal(0.00204m, broker.LastOcoQuantity);
        Assert.Equal("test-oco", trade.OcoListId);
        Assert.Equal(0, broker.ClosingOrderCalls);
        Assert.Equal(0.00204m * EntryPrice, trade.TotalValue);
        Assert.Equal(BtcFee * EntryPrice, trade.Fees);
        // Cash still reflects everything spent: the full executed quantity.
        Assert.Equal(startingBalance - ExecutedQuantity * EntryPrice,
            (await context.Portfolio.SingleAsync()).CurrentBalance);
    }

    [Fact]
    public async Task Usdt_fee_entry_keeps_aligned_quantity_and_adds_no_dust_note()
    {
        await using var database = await TestDatabase.CreateAsync();
        var broker = new TestBroker
        {
            QuantityStepSize = StepSize,
            MarketOrderFill = new TradeFill("entry", 0.002m, 50_000m, 0.1m, "USDT")
        };
        var service = CreateTradingService(database.Context, broker);

        var trade = await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, 0.002m, stopLoss: 49_000m, takeProfit: 51_000m);

        Assert.Equal(0.002m, trade.Quantity);
        Assert.Equal(0.002m, broker.LastOcoQuantity);
        Assert.DoesNotContain("DUST_QTY", trade.Notes);
        Assert.Equal(100m, trade.TotalValue);
        Assert.Equal(0.1m, trade.Fees);
    }

    [Fact]
    public async Task Bnb_fee_entry_keeps_quantity_and_converts_fee_once()
    {
        await using var database = await TestDatabase.CreateAsync();
        var broker = new TestBroker
        {
            QuantityStepSize = StepSize,
            CurrentPriceCallback = symbol =>
                Task.FromResult(symbol == "BNBUSDT" ? 600m : 50_000m),
            MarketOrderFill = new TradeFill("entry", 0.002m, 50_000m, 0.0002m, "BNB")
        };
        var service = CreateTradingService(database.Context, broker);

        var trade = await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, 0.002m, stopLoss: 49_000m, takeProfit: 51_000m);

        Assert.Equal(0.002m, trade.Quantity);
        Assert.DoesNotContain("DUST_QTY", trade.Notes);
        Assert.Equal(100m, trade.TotalValue);
        Assert.Equal(0.12m, trade.Fees);
    }

    [Fact]
    public async Task Below_min_notional_after_rounding_skips_oco_and_flags_trade()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var broker = CreateBtcFeeBroker(minNotional: 100m);
        var service = CreateTradingService(context, broker);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ExecuteTradeAsync(
                "BTCUSDT", TradeType.Buy, ExecutedQuantity,
                stopLoss: StopLoss, takeProfit: TakeProfit));

        Assert.Contains("minimum notional", exception.Message);
        Assert.Equal(0, broker.OcoCalls);
        Assert.Equal(0, broker.ClosingOrderCalls);
        var trade = await context.Trades.SingleAsync();
        Assert.Equal(TradeStatus.Executed, trade.Status);
        Assert.Null(trade.OcoListId);
        Assert.Contains("OCO_SKIPPED", trade.Notes);
    }

    [Fact]
    public async Task Quantity_rounding_to_zero_leaves_trade_pending_for_reconciliation()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        // The requested 0.002 is exactly one step, so it passes the pre-order
        // rounding check; the BTC fee then leaves 0.001998, which rounds to zero.
        var broker = new TestBroker
        {
            QuantityStepSize = 0.002m,
            MarketOrderFill = new TradeFill("entry", 0.002m, 50_000m, 0.000002m, "BTC")
        };
        var service = CreateTradingService(context, broker);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ExecuteTradeAsync(
                "BTCUSDT", TradeType.Buy, 0.002m,
                stopLoss: 49_000m, takeProfit: 51_000m));

        var trade = await context.Trades.SingleAsync();
        Assert.Equal(TradeStatus.Pending, trade.Status);
        Assert.StartsWith("CLIENT:", trade.Notes);
        Assert.Contains("PENDING_RECONCILIATION", trade.Notes);
        Assert.Equal(0, broker.OcoCalls);
    }

    [Fact]
    public async Task Base_asset_fee_round_trip_at_same_price_loses_only_the_two_fees()
    {
        await using var database = await TestDatabase.CreateAsync();
        var exitFee = 0.00204m * EntryPrice * 0.001m;
        var broker = CreateBtcFeeBroker(
            closingFill: new TradeFill("close", 0.00204m, EntryPrice, exitFee, "USDT"));
        var service = CreateTradingService(database.Context, broker);

        var trade = await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, ExecutedQuantity,
            stopLoss: StopLoss, takeProfit: TakeProfit);
        var closed = await service.CloseTradeAsync(trade.Id);

        Assert.NotNull(closed);
        Assert.Equal(TradeStatus.Closed, closed!.Status);
        Assert.Equal(0.00204m, broker.LastClosingQuantity);
        var entryFee = BtcFee * EntryPrice;
        Assert.Equal(-(entryFee + exitFee), closed.ProfitLoss);
        Assert.Equal(entryFee + exitFee, closed.Fees);
    }

    [Fact]
    public async Task Usdt_fee_round_trip_at_same_price_loses_only_the_two_fees()
    {
        await using var database = await TestDatabase.CreateAsync();
        var broker = new TestBroker
        {
            QuantityStepSize = StepSize,
            MarketOrderFill = new TradeFill("entry", 0.002m, 50_000m, 0.1m, "USDT"),
            ClosingOrderFill = new TradeFill("close", 0.002m, 50_000m, 0.1m, "USDT")
        };
        var service = CreateTradingService(database.Context, broker);

        var trade = await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, 0.002m, stopLoss: 49_000m, takeProfit: 51_000m);
        var closed = await service.CloseTradeAsync(trade.Id);

        Assert.NotNull(closed);
        Assert.Equal(-0.2m, closed!.ProfitLoss);
    }

    [Fact]
    public async Task Pending_reconciliation_with_base_asset_fee_rounds_quantity_and_cost_basis()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var startingBalance = (await context.Portfolio.SingleAsync()).CurrentBalance;
        var broker = new TestBroker
        {
            QuantityStepSize = StepSize,
            OrderByClientId = new TradeFill(
                "resolved-order", ExecutedQuantity, EntryPrice, BtcFee, "BTC")
        };
        context.Trades.Add(new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = EntryPrice,
            Quantity = ExecutedQuantity,
            TotalValue = ExecutedQuantity * EntryPrice,
            Status = TradeStatus.Pending,
            Notes = "CLIENT:TB-p6"
        });
        await context.SaveChangesAsync();
        var service = CreateTradingService(context, broker);

        await service.ResolvePendingTradesAsync();

        var trade = await context.Trades.SingleAsync();
        Assert.Equal(TradeStatus.Executed, trade.Status);
        Assert.Equal(0.00204m, trade.Quantity);
        Assert.Equal(0.00204m * EntryPrice, trade.TotalValue);
        Assert.Contains("Resolved: Filled", trade.Notes);
        Assert.Contains("DUST_QTY=0.00000795", trade.Notes);
        Assert.Equal(startingBalance - ExecutedQuantity * EntryPrice,
            (await context.Portfolio.SingleAsync()).CurrentBalance);
    }

    [Fact]
    public async Task Successful_emergency_close_records_oco_failure_reason_in_notes()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var broker = new TestBroker
        {
            QuantityStepSize = StepSize,
            MarketOrderFill = new TradeFill("entry", 0.002m, 50_000m, 0.1m, "USDT"),
            OcoException = new InvalidOperationException(
                "Binance rejected the OCO order: test reason")
        };
        var service = CreateTradingService(context, broker);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ExecuteTradeAsync(
                "BTCUSDT", TradeType.Buy, 0.002m,
                stopLoss: 49_000m, takeProfit: 51_000m));

        Assert.Contains("The position was closed", exception.Message);
        Assert.Equal(1, broker.ClosingOrderCalls);
        var trade = await context.Trades.SingleAsync();
        await context.Entry(trade).ReloadAsync();
        Assert.Equal(TradeStatus.Closed, trade.Status);
        Assert.Contains(
            "OCO_FAILED; emergency closed: Binance rejected the OCO order: test reason",
            trade.Notes);
        Assert.Contains("close=test-close-order", trade.Notes);
    }

    [Fact]
    public async Task Emergency_close_note_is_kept_within_the_notes_column_limit()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var broker = new TestBroker
        {
            MarketOrderFill = new TradeFill("entry", 0.002m, 50_000m, 0.1m, "USDT"),
            OcoException = new InvalidOperationException(new string('x', 800))
        };
        var service = CreateTradingService(context, broker);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ExecuteTradeAsync(
                "BTCUSDT", TradeType.Buy, 0.002m,
                stopLoss: 49_000m, takeProfit: 51_000m));

        var trade = await context.Trades.SingleAsync();
        await context.Entry(trade).ReloadAsync();
        Assert.Equal(TradeStatus.Closed, trade.Status);
        Assert.NotNull(trade.Notes);
        Assert.True(trade.Notes!.Length <= 500);
        Assert.StartsWith("entry | close=test-close-order | OCO_FAILED; emergency closed: ", trade.Notes);
    }

    private static TestBroker CreateBtcFeeBroker(
        decimal minNotional = 0m, TradeFill? closingFill = null) =>
        new()
        {
            QuantityStepSize = StepSize,
            MinNotional = minNotional,
            CurrentPrice = EntryPrice,
            MarketOrderFill = new TradeFill(
                "entry", ExecutedQuantity, EntryPrice, BtcFee, "BTC"),
            ClosingOrderFill = closingFill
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
