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
    public async Task Auto_trading_does_not_match_signals_for_other_symbols()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var signal = new Signal
        {
            Symbol = "ETHUSDT",
            Type = SignalType.Buy,
            Price = 50_000m,
            Source = "RSI",
            CandleTimestamp = DateTime.UtcNow
        };
        context.Signals.Add(signal);
        await context.SaveChangesAsync();

        var service = CreateTradingService(context, new TestBroker());
        var actions = await service.RunAutoTradingCycleAsync();

        Assert.Equal(0, actions);
        Assert.Empty(await context.Trades.ToListAsync());
        Assert.False(signal.IsExecuted);
    }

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
        var broker = new TestBroker
        {
            OrderByClientId = new TradeFill(
                "test-resolved-order", 0.001m, 50_000m, 0.000001m, "BTC")
        };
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
        Assert.Equal(0.000999m, trade.Quantity);
        Assert.Equal(50_000m, trade.EntryPrice);
        Assert.Equal(50m, trade.TotalValue);
        Assert.Equal(0.05m, trade.Fees);
        Assert.Equal(startingBalance - 50m, portfolio.CurrentBalance);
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
    public async Task Missing_open_trade_price_skips_risk_checks_and_preserves_equity()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var portfolio = await context.Portfolio.SingleAsync();
        portfolio.CurrentBalance = 0m;
        portfolio.TotalEquity = 100m;
        portfolio.HighWaterMark = 100m;
        portfolio.StartOfDayEquity = 100m;
        portfolio.LastRiskCheckDate = DateTime.UtcNow;
        context.Trades.Add(new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 100m,
            Quantity = 1m,
            TotalValue = 100m,
            Status = TradeStatus.Executed,
            ExecutedAt = DateTime.UtcNow,
            Notes = "test-order"
        });
        await context.SaveChangesAsync();

        var safety = new TestSafetyService { IsArmed = true };
        var service = CreateTradingService(
            context, new TestBroker { CurrentPrice = 0m }, safety);
        await service.UpdatePortfolioAsync();

        Assert.False(safety.IsKillSwitchActive);
        Assert.Equal(100m, portfolio.TotalEquity);
        Assert.Equal(100m, portfolio.HighWaterMark);
    }

    [Fact]
    public async Task Portfolio_stale_update_throws_concurrency_exception()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using (var setupContext = new AppDbContext(options))
            await setupContext.Database.EnsureCreatedAsync();

        await using var firstContext = new AppDbContext(options);
        await using var secondContext = new AppDbContext(options);
        var firstPortfolio = await firstContext.Portfolio.SingleAsync();
        var secondPortfolio = await secondContext.Portfolio.SingleAsync();

        firstPortfolio.CurrentBalance -= 100m;
        await firstContext.SaveChangesAsync();

        Assert.NotNull(firstPortfolio.RowVersion);
        secondPortfolio.CurrentBalance -= 50m;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
            () => secondContext.SaveChangesAsync());
    }

    [Fact]
    public async Task Portfolio_update_returns_latest_state_after_concurrency_conflict()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var originalPortfolio = await context.Portfolio.SingleAsync();
        originalPortfolio.InitialBalance = 1_000m;
        originalPortfolio.CurrentBalance = 1_000m;
        originalPortfolio.TotalEquity = 1_000m;
        originalPortfolio.HighWaterMark = 1_000m;
        originalPortfolio.StartOfDayEquity = 1_000m;
        originalPortfolio.LastRiskCheckDate = DateTime.UtcNow;
        context.Trades.Add(new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 100m,
            Quantity = 1m,
            TotalValue = 100m,
            Status = TradeStatus.Executed,
            ExecutedAt = DateTime.UtcNow,
            Notes = "test-order"
        });
        await context.SaveChangesAsync();

        var broker = new TestBroker
        {
            CurrentPriceCallback = async _ =>
            {
                await using var concurrentContext = new AppDbContext(options);
                var concurrentPortfolio =
                    await concurrentContext.Portfolio.SingleAsync();
                concurrentPortfolio.CurrentBalance += 50m;
                await concurrentContext.SaveChangesAsync();
                return 100m;
            }
        };
        var service = CreateTradingService(context, broker);

        var latestPortfolio = await service.UpdatePortfolioAsync();

        Assert.Equal(1_050m, latestPortfolio.CurrentBalance);
        Assert.NotSame(originalPortfolio, latestPortfolio);
        Assert.Equal(EntityState.Detached, context.Entry(originalPortfolio).State);
    }

    [Fact]
    public async Task Stop_loss_trails_up_by_two_atr_without_loosening()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        context.Trades.AddRange(
            new Trade
            {
                Symbol = "BTCUSDT",
                Type = TradeType.Buy,
                EntryPrice = 90m,
                Quantity = 1m,
                TotalValue = 90m,
                StopLoss = 90m,
                Status = TradeStatus.Executed,
                ExecutedAt = DateTime.UtcNow,
                Notes = "trail-test-1"
            },
            new Trade
            {
                Symbol = "BTCUSDT",
                Type = TradeType.Buy,
                EntryPrice = 98m,
                Quantity = 1m,
                TotalValue = 98m,
                StopLoss = 98m,
                Status = TradeStatus.Executed,
                ExecutedAt = DateTime.UtcNow,
                Notes = "trail-test-2"
            },
            new Trade
            {
                Symbol = "BTCUSDT",
                Type = TradeType.Buy,
                EntryPrice = 90m,
                Quantity = 1m,
                TotalValue = 90m,
                Status = TradeStatus.Executed,
                ExecutedAt = DateTime.UtcNow,
                Notes = "trail-test-3"
            });
        context.MarketData.Add(new MarketData
        {
            Symbol = "BTCUSDT",
            Timeframe = "1h",
            Open = 99m,
            High = 101m,
            Low = 98m,
            Close = 100m,
            Volume = 1m,
            Timestamp = DateTime.UtcNow,
            CloseTime = DateTime.UtcNow.AddHours(1),
            IsClosed = true,
            ATR = 2m
        });
        await context.SaveChangesAsync();

        var trades = await context.Trades
            .OrderBy(trade => trade.Id)
            .ToListAsync();
        var service = CreateTradingService(
            context, new TestBroker { CurrentPrice = 100m });

        var anyClosed = await service.CheckStopLossAndTakeProfitAsync();

        Assert.False(anyClosed);
        Assert.Equal(96m, trades[0].StopLoss);
        Assert.Equal(98m, trades[1].StopLoss);
        Assert.Equal(3, trades.Count);

        context.ChangeTracker.Clear();
        var persistedTrades = await context.Trades
            .OrderBy(trade => trade.Id)
            .ToListAsync();
        Assert.Equal(96m, persistedTrades[0].StopLoss);
        Assert.Equal(98m, persistedTrades[1].StopLoss);
        Assert.Equal(96m, persistedTrades[2].StopLoss);
    }

    [Fact]
    public async Task Micro_target_trade_closes_at_configured_profit_threshold()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var trade = new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 100m,
            Quantity = 1m,
            TotalValue = 100m,
            TakeProfit = 200m,
            Status = TradeStatus.Executed,
            ExecutedAt = DateTime.UtcNow,
            SignalSource = "MicroTarget (15m)"
        };
        context.Trades.Add(trade);
        await context.SaveChangesAsync();

        var service = CreateTradingService(
            context,
            new TestBroker
            {
                CurrentPrice = 100.5m,
                ClosingOrderFill = new TradeFill(
                    "micro-target-close", 1m, 100.5m, 0m, "USDT")
            },
            microTargetProfitPercent: 0.5m);

        var anyClosed = await service.CheckStopLossAndTakeProfitAsync();

        Assert.True(anyClosed);
        Assert.Equal(TradeStatus.TakeProfitHit, trade.Status);
        Assert.Equal(100.5m, trade.ExitPrice);
    }

    [Fact]
    public async Task Micro_target_does_not_exceed_configured_daily_trade_limit()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var strategy = await context.Strategies.SingleAsync(
            item => item.Type == StrategyType.MicroTarget);
        context.Trades.Add(new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 100m,
            Quantity = 1m,
            TotalValue = 100m,
            Status = TradeStatus.Closed,
            Strategy = strategy.Name,
            ExecutedAt = DateTime.UtcNow,
            ClosedAt = DateTime.UtcNow
        });
        context.Signals.Add(new Signal
        {
            Symbol = "BTCUSDT",
            Type = SignalType.Buy,
            Price = 100m,
            Source = "MicroTarget (15m)",
            CandleTimestamp = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        var broker = new TestBroker();
        var service = CreateTradingService(
            context,
            broker,
            microTargetEnabled: true,
            microTargetMaxDailyTrades: 1);

        var actions = await service.RunAutoTradingCycleAsync();

        Assert.Equal(0, actions);
        Assert.Equal(0, broker.MarketOrderCalls);
        Assert.Single(await context.Trades.ToListAsync());
    }

    [Fact]
    public async Task Trade_with_symbol_outside_whitelist_is_rejected()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var broker = new TestBroker();
        var service = CreateTradingService(context, broker);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ExecuteTradeAsync("SHIBUSDT", TradeType.Buy, 0.001m));

        Assert.Contains("not in the allowed trading whitelist", exception.Message);
        Assert.Equal(0, broker.MarketOrderCalls);
    }

    [Fact]
    public async Task Configured_whitelist_controls_allowed_trade_symbols()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var service = CreateTradingService(
            context, new TestBroker(), allowedSymbols: new[] { "BTCUSDT" });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ExecuteTradeAsync("ETHUSDT", TradeType.Buy, 0.001m));

        Assert.Contains("not in the allowed trading whitelist", exception.Message);
    }

    [Fact]
    public async Task Signal_generation_skips_non_whitelisted_symbols()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var now = DateTime.UtcNow;
        var candles = Enumerable.Range(0, 50)
            .Select(index => new MarketData
            {
                Symbol = "BNBUSDT",
                Open = 100m,
                High = 101m,
                Low = 99m,
                Close = 100m,
                Volume = 1m,
                Timestamp = now.AddMinutes(index),
                CloseTime = now.AddMinutes(index + 1),
                IsClosed = true,
                SMA20 = index == 49 ? 101m : 100m,
                SMA50 = 100m
            });
        context.MarketData.AddRange(candles);
        await context.SaveChangesAsync();

        var newsService = new TestNewsService();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TradingBot:AllowedSymbols:0"] = "BTCUSDT",
                ["TradingBot:AllowedSymbols:1"] = "ETHUSDT"
            })
            .Build();
        var service = new SignalService(
            context,
            new TestMarketDataService(),
            newsService,
            NullLogger<SignalService>.Instance,
            configuration);

        var signals = await service.GenerateSignalsAsync("BNBUSDT");

        Assert.Empty(signals);
        Assert.Equal(0, await context.Signals.CountAsync());
        Assert.Equal(0, newsService.CallCount);
    }

    [Fact]
    public async Task Active_signals_are_filtered_to_configured_symbols()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        context.Signals.AddRange(
            new Signal
            {
                Symbol = "BTCUSDT",
                Type = SignalType.Buy,
                Price = 50_000m,
                Confidence = 80,
                Source = "test",
                CandleTimestamp = DateTime.UtcNow
            },
            new Signal
            {
                Symbol = "BNBUSDT",
                Type = SignalType.Buy,
                Price = 500m,
                Confidence = 90,
                Source = "test",
                CandleTimestamp = DateTime.UtcNow.AddMinutes(1)
            });
        await context.SaveChangesAsync();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TradingBot:AllowedSymbols:0"] = "BTCUSDT",
                ["TradingBot:AllowedSymbols:1"] = "ETHUSDT"
            })
            .Build();
        var service = new SignalService(
            context,
            new TestMarketDataService(),
            new TestNewsService(),
            NullLogger<SignalService>.Instance,
            configuration);

        var signals = await service.GetActiveSignalsAsync();

        Assert.Collection(signals, signal => Assert.Equal("BTCUSDT", signal.Symbol));
    }

    [Fact]
    public void Safety_service_activates_kill_switch_from_configuration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TradingBot:Safety:KillSwitch"] = "true"
            })
            .Build();

        var safety = new SafetyService(configuration);

        Assert.True(safety.IsKillSwitchActive);
        Assert.Equal("Config KillSwitch=true on startup", safety.KillSwitchReason);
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
    public async Task Execute_trade_rejects_buy_after_price_drift_exceeds_half_percent()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var broker = new TestBroker { CurrentPrice = 50_300m };
        var service = CreateTradingService(context, broker);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ExecuteTradeAsync(
                "BTCUSDT", TradeType.Buy, 0.001m,
                signalPrice: 50_000m));

        Assert.Equal(
            "Price drifted too far from signal. Signal: 50000, Live: 50300",
            exception.Message);
        Assert.Equal(0, broker.MarketOrderCalls);
        Assert.Empty(await context.Trades.ToListAsync());
    }

    [Fact]
    public async Task Execute_trade_retries_when_portfolio_changes_during_order()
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
            BeforeMarketOrder = async () =>
            {
                await using var concurrentContext = new AppDbContext(options);
                var concurrentPortfolio =
                    await concurrentContext.Portfolio.SingleAsync();
                concurrentPortfolio.CurrentBalance += 100m;
                await concurrentContext.SaveChangesAsync();
            }
        };
        var service = CreateTradingService(context, broker);

        await service.ExecuteTradeAsync("BTCUSDT", TradeType.Buy, 0.001m);

        Assert.Equal(
            startingBalance + 50m,
            (await context.Portfolio.SingleAsync()).CurrentBalance);
        Assert.Equal(TradeStatus.Executed,
            (await context.Trades.SingleAsync()).Status);
    }

    [Fact]
    public async Task Close_trade_aborts_market_sell_when_oco_cancellation_fails()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var trade = new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 50_000m,
            Quantity = 0.001m,
            TotalValue = 50m,
            Status = TradeStatus.Executed,
            ExecutedAt = DateTime.UtcNow,
            OcoListId = "oco-list-client-id",
            Notes = "test-order"
        };
        context.Trades.Add(trade);
        await context.SaveChangesAsync();

        var broker = new TestBroker { OcoCancellationResult = false };
        var service = CreateTradingService(context, broker);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CloseTradeAsync(trade.Id));

        Assert.Equal(
            "Failed to cancel OCO. Aborting close to prevent double-sell.",
            exception.Message);
        Assert.Equal("oco-list-client-id", broker.LastCancelledOcoId);
        Assert.Equal(0, broker.ClosingOrderCalls);
        Assert.Equal(TradeStatus.Executed, trade.Status);
    }

    [Fact]
    public async Task Execute_trade_persists_placed_oco_list_id()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var broker = new TestBroker { OcoOrderId = "placed-oco-list-id" };
        var service = CreateTradingService(context, broker);
        var trade = await service.ExecuteTradeAsync(
            "BTCUSDT", TradeType.Buy, 0.001m,
            stopLoss: 49_000m, takeProfit: 51_000m);

        Assert.Equal("placed-oco-list-id", trade.OcoListId);
        Assert.Equal("placed-oco-list-id",
            (await context.Trades.SingleAsync()).OcoListId);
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

    [Fact]
    public async Task Close_trade_passes_original_quantity_and_records_actual_quantity_sold()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var trade = new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 50_000m,
            Quantity = 0.9995m,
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

        Assert.Equal(0.9995m, broker.LastClosingQuantity);
        Assert.Equal(0.999m, trade.Quantity);
        Assert.Equal(TradeStatus.Closed, trade.Status);
    }

    [Fact]
    public async Task Paper_broker_closes_with_rounded_quantity_and_rejects_zero_quantity()
    {
        var priceFeed = new TestPriceFeed();
        var broker = new PaperBroker(new TestSafetyService(), priceFeed);
        await broker.InitializeAsync(new[] { "BTCUSDT" });

        var fill = await broker.PlaceClosingMarketOrderAsync(
            "BTCUSDT", "SELL", 0.0105m);

        Assert.Equal(0.010m, fill.ExecutedQuantity);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => broker.PlaceClosingMarketOrderAsync(
                "BTCUSDT", "SELL", 0.0005m));
    }

    [Fact]
    public async Task Manual_close_after_partial_oco_preserves_cumulative_pnl_and_fees()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var portfolio = await context.Portfolio.SingleAsync();
        portfolio.CurrentBalance = 99_948m;
        portfolio.RealizedPnL = 7.912m;
        var trade = new Trade
        {
            Symbol = "BTCUSDT",
            Type = TradeType.Buy,
            EntryPrice = 100m,
            Quantity = 0.6m,
            TotalValue = 60m,
            Fees = 0.148m,
            ProfitLoss = 7.912m,
            Status = TradeStatus.Executed,
            ExecutedAt = DateTime.UtcNow,
            Notes = "test-order" +
                " | OCO_ENTRY_FEE_REMAINING:0.06" +
                " | OCO_EXIT_FEE_TOTAL:0.048" +
                " | OCO_CLOSED_QTY_TOTAL:0.4" +
                " | OCO_CLOSED_QUOTE_TOTAL:48" +
                " | OCO_CLOSED_COST_TOTAL:40"
        };
        context.Trades.Add(trade);
        await context.SaveChangesAsync();

        var broker = new TestBroker
        {
            ClosingOrderFill = new TradeFill(
                "test-close", 0.6m, 110m, 0.066m, "USDT")
        };
        var service = CreateTradingService(context, broker);
        await service.CloseTradeAsync(trade.Id);

        Assert.Equal(TradeStatus.Closed, trade.Status);
        Assert.Equal(114m, trade.ExitPrice);
        Assert.Equal(100m, trade.TotalValue);
        Assert.Equal(1m, trade.Quantity);
        Assert.Equal(0.214m, trade.Fees);
        Assert.Equal(13.786m, trade.ProfitLoss);
        Assert.Equal(100_013.934m,
            (await context.Portfolio.SingleAsync()).CurrentBalance);
        Assert.Equal(13.786m,
            (await context.Portfolio.SingleAsync()).RealizedPnL);
    }

    private static TradingBotService CreateTradingService(
        AppDbContext context,
        TestBroker broker,
        TestSafetyService? safety = null,
        string[]? allowedSymbols = null,
        bool microTargetEnabled = false,
        decimal? microTargetProfitPercent = null,
        int? microTargetMaxDailyTrades = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["TradingBot:MaxPositionSize"] = "1000",
            ["TradingBot:MaxOpenPositions"] = "10",
            ["TradingBot:MicroTargetMode:Enabled"] =
                microTargetEnabled.ToString()
        };
        if (microTargetProfitPercent.HasValue)
            settings["TradingBot:MicroTargetMode:TargetProfitPercent"] =
                microTargetProfitPercent.Value.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
        if (microTargetMaxDailyTrades.HasValue)
            settings["TradingBot:MicroTargetMode:MaxDailyTrades"] =
                microTargetMaxDailyTrades.Value.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
        if (allowedSymbols is not null)
        {
            for (var index = 0; index < allowedSymbols.Length; index++)
                settings[$"TradingBot:AllowedSymbols:{index}"] = allowedSymbols[index];
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        return new TradingBotService(
            context,
            new TestMarketDataService(),
            broker,
            configuration,
            NullLogger<TradingBotService>.Instance,
            safety ?? new TestSafetyService { IsArmed = true });
    }

    private sealed class TestBroker : IBrokerClient
    {
        public Exception? MarketOrderException { get; init; }
        public decimal CurrentPrice { get; init; } = 50_000m;
        public Func<string, Task<decimal>>? CurrentPriceCallback { get; init; }
        public TradeFill? MarketOrderFill { get; init; }
        public TradeFill? ClosingOrderFill { get; init; }
        public int MarketOrderCalls { get; private set; }
        public int ClosingOrderCalls { get; private set; }
        public string? LastClientOrderId { get; private set; }
        public decimal? LastClosingQuantity { get; private set; }
        public string? OcoOrderId { get; init; }
        public bool OcoCancellationResult { get; init; } = true;
        public string? LastCancelledOcoId { get; private set; }
        public TradeFill? OrderByClientId { get; init; }
        public string? LastLookupClientOrderId { get; private set; }
        public Exception? OrderLookupException { get; init; }
        public Func<Task>? BeforeMarketOrder { get; init; }

        public Task InitializeAsync(IEnumerable<string> symbols) => Task.CompletedTask;
        public Task<decimal> NormalizeQuantityAsync(string symbol, decimal quantity) =>
            Task.FromResult(quantity);
        public Task<decimal> GetCurrentPriceAsync(string symbol) =>
            CurrentPriceCallback?.Invoke(symbol) ?? Task.FromResult(CurrentPrice);
        public Task<List<MarketData>> GetHistoricalCandlesAsync(
            string symbol, DateTime from, DateTime to, string timeframe = "1h") =>
            Task.FromResult(new List<MarketData>());
        public Task<decimal> GetAvailableBalanceAsync(string quoteCurrency) =>
            Task.FromResult(1_000_000m);

        public async Task<TradeFill> PlaceMarketOrderAsync(
            string symbol, string side, decimal quantity, string clientOrderId)
        {
            MarketOrderCalls++;
            LastClientOrderId = clientOrderId;
            if (MarketOrderException is not null)
                throw MarketOrderException;

            if (BeforeMarketOrder is not null)
                await BeforeMarketOrder();

            return MarketOrderFill ??
                new TradeFill("test-order", quantity, 50_000m, 0m, "USDT");
        }

        public Task<TradeFill> PlaceClosingMarketOrderAsync(
            string symbol, string side, decimal quantity)
        {
            ClosingOrderCalls++;
            LastClosingQuantity = quantity;
            return Task.FromResult(ClosingOrderFill ??
                new TradeFill("test-close-order", quantity, 50_000m, 0m, "USDT"));
        }
        public Task<string> PlaceLimitOrderAsync(
            string symbol, string side, decimal quantity, decimal price) =>
            Task.FromResult("test-limit-order");
        public Task<List<Trade>> GetOpenExchangePositionsAsync() =>
            Task.FromResult(new List<Trade>());
        public Task<string> PlaceOcoOrderAsync(
            string symbol, string side, decimal quantity,
            decimal stopPrice, decimal limitPrice, string? clientOrderId = null) =>
            Task.FromResult(OcoOrderId ?? clientOrderId ?? "test-oco");
        public Task<(decimal StopPrice, decimal LimitPrice)> NormalizeOcoPricesAsync(
            string symbol, decimal stopPrice, decimal limitPrice) =>
            Task.FromResult((stopPrice, limitPrice));
        public Task SyncOpenTradesAsync(AppDbContext db, ILogger logger) =>
            Task.CompletedTask;
        public Task<bool> CancelOrderAsync(string orderId) => Task.FromResult(true);
        public Task<bool> CancelOcoAsync(string symbol, string listClientOrderId)
        {
            LastCancelledOcoId = listClientOrderId;
            return Task.FromResult(OcoCancellationResult);
        }
        public Task<object> GetOrderStatusAsync(string orderId) =>
            Task.FromResult<object>(new { Id = orderId, Status = "FILLED" });
        public Task<TradeFill?> GetOrderByClientIdAsync(
            string symbol, string clientOrderId)
        {
            LastLookupClientOrderId = clientOrderId;
            if (OrderLookupException is not null)
                return Task.FromException<TradeFill?>(OrderLookupException);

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

    private sealed class TestNewsService : INewsService
    {
        public int CallCount { get; private set; }

        public Task<double> GetCurrentMarketSentimentAsync()
        {
            CallCount++;
            return Task.FromResult(0.0);
        }
    }

    private sealed class TestPriceFeed : IPriceFeed
    {
        public Task<decimal> GetCurrentPriceAsync(string symbol) =>
            Task.FromResult(50_000m);

        public Task<Dictionary<string, decimal>> GetTickersAsync(
            IEnumerable<string> symbols) =>
            Task.FromResult(new Dictionary<string, decimal>());

        public Task<List<MarketData>> GetHistoricalCandlesAsync(
            string symbol, DateTime from, DateTime to, string timeframe = "1h") =>
            Task.FromResult(new List<MarketData>());

        public Task<Dictionary<string, (decimal StepSize, decimal MinNotional, decimal TickSize)>>
            GetExchangeFiltersAsync(IEnumerable<string> symbols) =>
            Task.FromResult(symbols.ToDictionary(
                symbol => symbol,
                _ => (0.001m, 10m, 0.01m)));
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
