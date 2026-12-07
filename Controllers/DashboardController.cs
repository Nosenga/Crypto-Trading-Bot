// Controllers/DashboardController.cs
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TradingBot.Data;
using TradingBot.Services;
using TradingBot.ViewModels;

namespace TradingBot.Controllers
{
    [Authorize]
    public class DashboardController : Controller
    {
        private readonly ITradingBotService _tradingService;
        private readonly ISignalService _signalService;
        private readonly IMarketDataService _marketService;
        private readonly AppDbContext _context;
        private readonly IConfiguration _configuration;
        private readonly ILogger<DashboardController> _logger;

        public DashboardController(
            ITradingBotService tradingService,
            ISignalService signalService,
            IMarketDataService marketService,
            AppDbContext context,
            IConfiguration configuration,
            ILogger<DashboardController> logger)
        {
            _tradingService = tradingService;
            _signalService = signalService;
            _marketService = marketService;
            _context = context;
            _configuration = configuration;
            _logger = logger;
        }

        public async Task<IActionResult> Index()
        {
            var stats = await _tradingService.GetDashboardStatsAsync();
            var signals = await _signalService.GetActiveSignalsAsync();

            string currentRegime;
            try
            {
                currentRegime =
                    await _signalService.GetMarketRegimeAsync("BTCUSDT");
            }
            catch (InvalidOperationException exception)
            {
                currentRegime = "Unavailable";
                _logger.LogInformation(
                    exception,
                    "BTCUSDT market regime is not available yet.");
            }

            var recentSignals = await _context.Signals
                .OrderByDescending(signal => signal.GeneratedAt)
                .ThenByDescending(signal => signal.Id)
                .Take(3)
                .ToListAsync();
            var activeStrategyTypes = await _context.Strategies
                .Where(strategy =>
                    strategy.Status == Models.StrategyStatus.Active)
                .Select(strategy => strategy.Type)
                .Distinct()
                .ToListAsync();
            var activeSignalSources = activeStrategyTypes
                .Select(GetSignalSource)
                .OfType<string>()
                .SelectMany(source => new[]
                {
                    source,
                    $"{source} (15m)"
                })
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var symbols = (_configuration
                .GetSection("TradingBot:AllowedSymbols")
                .Get<string[]>() ?? new[] { "BTCUSDT", "ETHUSDT" })
                .Select(symbol => symbol.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var prices = await _marketService.GetPriceUpdatesAsync(symbols);
            var equityHistory = await _context.EquitySnapshots
                .Where(snapshot =>
                    snapshot.Timestamp >= DateTime.UtcNow.AddDays(-30))
                .OrderBy(snapshot => snapshot.Timestamp)
                .ToListAsync();
            if (equityHistory.Count < 2)
            {
                var now = DateTime.UtcNow;
                var initialBalance = (decimal)stats["InitialBalance"];
                equityHistory = new List<Models.EquitySnapshot>
                {
                    new()
                    {
                        Timestamp = now.AddHours(-1),
                        TotalEquity = initialBalance
                    },
                    new()
                    {
                        Timestamp = now,
                        TotalEquity = initialBalance
                    }
                };
            }

            var viewModel = new DashboardViewModel
            {
                TotalEquity = (decimal)stats["TotalEquity"],
                CurrentBalance = (decimal)stats["CurrentBalance"],
                UnrealizedPnL = (decimal)stats["UnrealizedPnL"],
                RealizedPnL = (decimal)stats["RealizedPnL"],
                TotalPnL = (decimal)stats["TotalPnL"],
                ReturnPercent = (decimal)stats["ReturnPercent"],
                OpenPositions = (int)stats["OpenPositions"],
                WinRate = (double)stats["WinRate"],
                TotalTrades = (int)stats["TotalTrades"],
                ActiveStrategies = (int)stats["ActiveStrategies"],
                CurrentRegime = currentRegime,
                StrategyAdvice = GetStrategyAdvice(currentRegime),
                BotStatusReason = GetBotStatusReason(
                    currentRegime, recentSignals, activeSignalSources),
                RecentTrades = (List<Models.Trade>)stats["RecentTrades"],
                OpenTrades = (List<Models.Trade>)stats["OpenTradeList"],
                ActiveSignals = signals,
                RecentSignals = recentSignals,
                EquityHistory = equityHistory,
                LivePrices = prices,
                News = await _context.NewsSentiments
                    .OrderByDescending(n => n.PublishedAt)
                    .Take(5)
                    .ToListAsync()
            };

            return View(viewModel);
        }

        private static string? GetSignalSource(Models.StrategyType type) =>
            type switch
            {
                Models.StrategyType.MovingAverageCross => "MA Crossover",
                Models.StrategyType.RSI => "RSI",
                Models.StrategyType.MACD => "MACD",
                Models.StrategyType.BollingerBands => "Bollinger Bands",
                Models.StrategyType.BollingerReversion => "Bollinger Reversion",
                Models.StrategyType.Confluence => "Confluence",
                Models.StrategyType.VolumeBreakout => "Volume Breakout",
                Models.StrategyType.MicroTarget => "MicroTarget",
                _ => null
            };

        private static string GetBotStatusReason(
            string regime,
            List<Models.Signal> recentSignals,
            HashSet<string> activeSignalSources)
        {
            var latestMatchingSignal = recentSignals.FirstOrDefault(
                signal => activeSignalSources.Contains(signal.Source));
            if (latestMatchingSignal != null)
            {
                return latestMatchingSignal.IsExecuted
                    ? $"The latest signal from {latestMatchingSignal.Source} " +
                      "was executed."
                    : $"The latest signal from {latestMatchingSignal.Source} " +
                      "was not executed.";
            }

            return regime switch
            {
                "Trending" =>
                    "Waiting for a valid setup. The market is Trending, so " +
                    "mean-reversion signals (RSI/Bollinger) are being ignored.",
                "Ranging" =>
                    "Waiting for a valid setup. The market is Ranging, so " +
                    "trend-following signals (MA Crossover/MACD) are being ignored.",
                "Choppy" =>
                    "Waiting for a valid setup. Market conditions are Choppy, " +
                    "so strategy signals are being ignored until the regime is clearer.",
                _ =>
                    "Waiting for a valid setup. The market regime is " +
                    "unavailable, so no recent signals match an active strategy."
            };
        }

        private static string GetStrategyAdvice(string regime) =>
            regime switch
            {
                "Trending" =>
                    "Market is trending strongly. MA Crossover is active. " +
                    "Avoid mean-reversion strategies until volatility decreases.",
                "Ranging" =>
                    "Market is ranging. RSI and Bollinger strategies are " +
                    "active; trend-following strategies are paused.",
                "Choppy" =>
                    "Market conditions are choppy. Exercise caution while " +
                    "the market regime remains unclear.",
                _ =>
                    "Market regime is unavailable until a closed 1-hour " +
                    "candle has enough data for ADX."
            };
    }
}