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

            var regimes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var symbol in (_configuration.GetSection("TradingBot:AllowedSymbols")
                         .Get<string[]>() ?? new[] { "BTCUSDT", "ETHUSDT" })
                     .Where(symbol => !string.IsNullOrWhiteSpace(symbol))
                     .Select(symbol => symbol.Trim().ToUpperInvariant()).Distinct())
            {
                try { regimes[symbol] = await _signalService.GetMarketRegimeAsync(symbol); }
                catch (InvalidOperationException exception)
                {
                    regimes[symbol] = "Unavailable";
                    _logger.LogInformation(exception, "{Symbol} market regime is not available yet.", symbol);
                }
            }
            var currentRegime = regimes.GetValueOrDefault("BTCUSDT", "Unavailable");

            var recentSignals = await _context.Signals
                .OrderByDescending(signal => signal.GeneratedAt)
                .ThenByDescending(signal => signal.Id)
                .Take(3)
                .ToListAsync();
            var reasoningSignals = await _context.Signals
                .OrderByDescending(signal => signal.GeneratedAt)
                .ThenByDescending(signal => signal.Id)
                .ToListAsync();
            var strategies = await _context.Strategies.ToListAsync();
            var activeSignalSources = strategies.Select(strategy => strategy.Type)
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
                RegimesBySymbol = regimes,
                StrategyAdvice = GetStrategyAdvice(currentRegime),
                BotStatusReason = await GetBotStatusReasonAsync(
                    reasoningSignals, activeSignalSources, strategies, regimes),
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

        private async Task<string> GetBotStatusReasonAsync(
            List<Models.Signal> recentSignals,
            HashSet<string> activeSignalSources,
            List<Models.Strategy> strategies,
            Dictionary<string, string> regimes)
        {
            var latestMatchingSignal = recentSignals.FirstOrDefault(
                signal => activeSignalSources.Contains(signal.Source) &&
                    strategies.Any(strategy => strategy.Symbol == signal.Symbol &&
                        GetSignalSource(strategy.Type) is string source &&
                        (signal.Source == source || signal.Source == $"{source} (15m)")));
            if (latestMatchingSignal != null)
            {
                var signal = latestMatchingSignal;
                if (signal.ExpiresAt is DateTime expires && expires <= DateTime.UtcNow)
                    return $"Signal from {signal.Source} expired.";
                if (!string.IsNullOrWhiteSpace(signal.RejectionReason))
                    return signal.RejectionReason;
                var tradeExists = await _context.Trades.AnyAsync(trade =>
                    trade.Symbol == signal.Symbol && trade.SignalSource == signal.Source &&
                    trade.Status != Models.TradeStatus.Cancelled);
                if (signal.IsExecuted && tradeExists)
                    return $"Signal from {signal.Source} was executed.";
                return $"Signal from {signal.Source} is awaiting execution.";
            }

            var regime = regimes.GetValueOrDefault("BTCUSDT", "Unavailable");
            return regime switch
            {
                "Trending" =>
                    "Waiting for a valid setup. The market is trending; no matching signal is available.",
                "Ranging" =>
                    "Waiting for a valid setup. The market is ranging; no matching signal is available.",
                "Choppy" =>
                    "Waiting for a valid setup. Market conditions are choppy.",
                _ =>
                    "Waiting for a valid setup. The market regime is unavailable."
            };
        }

        private static string GetStrategyAdvice(string regime) => regime switch
        {
            "Trending" => "Market is trending strongly. Review enabled strategies and their pause state.",
            "Ranging" => "Market is ranging. Review enabled strategies and their pause state.",
            "Choppy" => "Market conditions are choppy. Exercise caution while the regime remains unclear.",
            _ => "Market regime is unavailable until a closed 1-hour candle has enough data for ADX."
        };
    }
}
