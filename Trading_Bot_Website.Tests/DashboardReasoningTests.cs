using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Mvc;
using TradingBot.Controllers;
using TradingBot.Data;
using TradingBot.Models;
using TradingBot.Services;
using TradingBot.ViewModels;
using static Trading_Bot_Website.Tests.TradingBotTestHelper;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class DashboardReasoningTests
{
    [Fact]
    public async Task Reasoning_reports_manual_pause_not_regime_pause()
    {
        await using var f = await Fixture.CreateAsync();
        var signal = f.Signal(rejection: "Strategy paused manually.");
        Assert.Contains("manually", await f.Reason(signal));
    }

    [Fact]
    public async Task Reasoning_reports_regime_pause_when_paused_by_regime()
    {
        await using var f = await Fixture.CreateAsync();
        var signal = f.Signal(rejection: "Strategy paused by regime.");
        Assert.Contains("regime", await f.Reason(signal));
    }

    [Fact]
    public async Task Reasoning_reports_expired_signal()
    {
        await using var f = await Fixture.CreateAsync();
        var signal = f.Signal(rejection: "Drift guard rejected the signal.");
        signal.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        Assert.Contains("expired", await f.Reason(signal));
    }

    [Fact]
    public async Task Reasoning_reports_kill_switch_block()
    {
        await using var f = await Fixture.CreateAsync();
        Assert.Equal("Kill switch active.", await f.Reason(
            f.Signal(rejection: "Kill switch active.")));
    }

    [Fact]
    public async Task Reasoning_reports_daily_cap_block_for_micro_target()
    {
        await using var f = await Fixture.CreateAsync(StrategyType.MicroTarget);
        Assert.Equal("MicroTarget daily cap reached.", await f.Reason(
            f.Signal("MicroTarget (15m)", "MicroTarget daily cap reached.")));
    }

    [Fact]
    public async Task Reasoning_reports_drift_rejection()
    {
        await using var f = await Fixture.CreateAsync();
        Assert.Equal("Drift guard rejected the signal.", await f.Reason(
            f.Signal(rejection: "Drift guard rejected the signal.")));
    }

    [Fact]
    public async Task Reasoning_reports_executed_with_matching_trade()
    {
        await using var f = await Fixture.CreateAsync();
        var signal = f.Signal();
        signal.IsExecuted = true;
        f.Context.Trades.Add(new Trade
        {
            Symbol = signal.Symbol, Type = TradeType.Buy, EntryPrice = signal.Price,
            Quantity = 0.01m, Status = TradeStatus.Executed,
            SignalSource = signal.Source
        });
        await f.Context.SaveChangesAsync();
        Assert.Contains("executed", await f.Reason(signal));
    }

    [Fact]
    public async Task Reasoning_reports_regime_for_each_allowed_symbol()
    {
        await using var f = await Fixture.CreateAsync();
        var result = Assert.IsType<ViewResult>(await f.Controller.Index());
        var model = Assert.IsType<DashboardViewModel>(result.Model);
        Assert.Equal("Trending", model.RegimesBySymbol["BTCUSDT"]);
        Assert.Equal("Ranging", model.RegimesBySymbol["ETHUSDT"]);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly TestSignalService _signals = new();
        private Fixture(SqliteConnection connection, AppDbContext context)
        {
            _connection = connection;
            Context = context;
            var config = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["TradingBot:AllowedSymbols:0"] = "BTCUSDT",
                    ["TradingBot:AllowedSymbols:1"] = "ETHUSDT"
                }).Build();
            Controller = new DashboardController(new TestTradingService(), _signals,
                new TestMarketDataService(), context, config,
                NullLogger<DashboardController>.Instance);
        }
        public AppDbContext Context { get; }
        public DashboardController Controller { get; }

        public static async Task<Fixture> CreateAsync(
            StrategyType type = StrategyType.RSI)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).Options);
            await context.Database.EnsureCreatedAsync();
            var strategy = await context.Strategies.FirstAsync(item => item.Type == type);
            await context.SaveChangesAsync();
            return new Fixture(connection, context);
        }

        public Signal Signal(string source = "RSI (15m)", string? rejection = null)
        {
            var signal = new Signal
            {
                Symbol = "BTCUSDT", Type = SignalType.Buy, Source = source,
                Price = 50_000m, CandleTimestamp = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddHours(1), RejectionReason = rejection
            };
            Context.Signals.Add(signal);
            Context.SaveChanges();
            return signal;
        }

        public async Task<string> Reason(Signal signal)
        {
            var method = typeof(DashboardController).GetMethod(
                "GetBotStatusReasonAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "RSI", "RSI (15m)", "MicroTarget", "MicroTarget (15m)" };
            var strategies = await Context.Strategies.ToListAsync();
            var task = (Task<string>)method.Invoke(Controller, new object[]
            {
                new List<Signal> { signal }, sources, strategies,
                new Dictionary<string, string> { ["BTCUSDT"] = "Trending" }
            })!;
            return await task;
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class TestSignalService : ISignalService
    {
        public Task<List<Signal>> GenerateSignalsAsync(string symbol) => Task.FromResult(new List<Signal>());
        public Task<string> GetMarketRegimeAsync(string symbol) => Task.FromResult(symbol == "ETHUSDT" ? "Ranging" : "Trending");
        public Task<List<Signal>> GetActiveSignalsAsync() => Task.FromResult(new List<Signal>());
        public Task<List<Signal>> GetSignalHistoryAsync(int count = 50) => Task.FromResult(new List<Signal>());
        public Task<Signal?> GetLatestSignalAsync(string symbol) => Task.FromResult<Signal?>(null);
    }

    private sealed class TestMarketDataService : IMarketDataService
    {
        public Task<List<MarketData>> GetHistoricalDataAsync(string symbol, DateTime from, DateTime to) => Task.FromResult(new List<MarketData>());
        public Task<MarketData?> GetLatestPriceAsync(string symbol) => Task.FromResult<MarketData?>(null);
        public Task<Dictionary<string, decimal>> GetPriceUpdatesAsync(List<string> symbols) => Task.FromResult(new Dictionary<string, decimal>());
        public Task<List<MarketData>> CalculateIndicatorsAsync(List<MarketData> data) => Task.FromResult(data);
        public Task RefreshRecentCandlesAsync(string symbol, string timeframe = "1m", int limit = 100) => Task.CompletedTask;
    }

    private sealed class TestTradingService : ITradingBotService
    {
        public Task<Dictionary<string, object>> GetDashboardStatsAsync() =>
            Task.FromResult(new Dictionary<string, object>
            {
                ["TotalEquity"] = 1_000_000m, ["CurrentBalance"] = 1_000_000m,
                ["UnrealizedPnL"] = 0m, ["RealizedPnL"] = 0m,
                ["TotalPnL"] = 0m, ["ReturnPercent"] = 0m,
                ["OpenPositions"] = 0, ["WinRate"] = 0d,
                ["TotalTrades"] = 0, ["ActiveStrategies"] = 1,
                ["InitialBalance"] = 1_000_000m,
                ["RecentTrades"] = new List<Trade>(),
                ["OpenTradeList"] = new List<Trade>()
            });
        public Task<Trade> ExecuteTradeAsync(string symbol, TradeType type, decimal quantity, string? strategy = null, decimal? stopLoss = null, decimal? takeProfit = null, double confidence = 80, string? signalSource = null, decimal? signalPrice = null) => throw new NotImplementedException();
        public Task<Trade> VerifyImportedTradeAsync(int tradeId, decimal entryPrice) => throw new NotImplementedException();
        public Task<Trade?> CloseTradeAsync(int tradeId) => throw new NotImplementedException();
        public Task<List<Trade>> GetOpenTradesAsync() => Task.FromResult(new List<Trade>());
        public Task<List<Trade>> GetTradeHistoryAsync(int count = 100) => Task.FromResult(new List<Trade>());
        public Task<Portfolio> GetPortfolioAsync() => throw new NotImplementedException();
        public Task<Portfolio> UpdatePortfolioAsync() => throw new NotImplementedException();
        public Task<bool> CheckStopLossAndTakeProfitAsync() => throw new NotImplementedException();
        public Task ResolvePendingTradesAsync() => Task.CompletedTask;
        public Task<int> RunAutoTradingCycleAsync() => Task.FromResult(0);
    }
}
