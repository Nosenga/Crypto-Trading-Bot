using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TradingBot.Controllers;
using TradingBot.Data;
using TradingBot.Models;
using TradingBot.ViewModels;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class StrategySecurityTests
{
    [Fact]
    public async Task Strategy_create_maps_only_view_model_fields_to_entity()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var controller = new StrategyController(context)
        {
            TempData = new TempDataDictionary(
                new DefaultHttpContext(), new TestTempDataProvider())
        };
        var model = new StrategyViewModel
        {
            Name = "Safe strategy",
            Description = "Created from the form",
            Type = StrategyType.Confluence,
            Symbol = "ETHUSDT",
            StopLossPercent = 2.5m,
            TakeProfitPercent = 5m,
            RiskPerTradePercent = 1m,
            MaxPositionSize = 500m,
            Parameters = "{}"
        };

        var result = await controller.Create(model);

        Assert.IsType<RedirectToActionResult>(result);
        var savedStrategy = await context.Strategies.SingleAsync(
            strategy => strategy.Name == model.Name);
        Assert.Equal(StrategyStatus.Active, savedStrategy.Status);
        Assert.Equal(0, savedStrategy.TotalTrades);
        Assert.Equal(0, savedStrategy.WinningTrades);
        Assert.Equal(0, savedStrategy.LosingTrades);
        Assert.Equal(0m, savedStrategy.TotalProfitLoss);
        Assert.Equal(0m, savedStrategy.MaxDrawdown);
    }

    [Fact]
    public async Task Unique_index_allows_only_one_executed_trade_per_strategy_and_symbol()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        context.Trades.AddRange(
            CreateTrade(TradeStatus.Executed),
            CreateTrade(TradeStatus.Executed));
        await Assert.ThrowsAsync<DbUpdateException>(
            () => context.SaveChangesAsync());

        context.ChangeTracker.Clear();
        context.Trades.AddRange(
            CreateTrade(TradeStatus.Closed),
            CreateTrade(TradeStatus.Closed));
        await context.SaveChangesAsync();

        Assert.Equal(2, await context.Trades.CountAsync(
            trade => trade.Status == TradeStatus.Closed));
    }

    private static Trade CreateTrade(TradeStatus status) => new()
    {
        Symbol = "BTCUSDT",
        Strategy = "Confluence Swing",
        Type = TradeType.Buy,
        EntryPrice = 50_000m,
        Quantity = 0.001m,
        Status = status
    };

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
