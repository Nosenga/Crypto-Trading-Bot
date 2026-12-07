// Controllers/TradingController.cs
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TradingBot.Services;
using TradingBot.ViewModels;

namespace TradingBot.Controllers
{
    [Authorize]
    public class TradingController : Controller
    {
        private readonly ITradingBotService _tradingService;
        private readonly IMarketDataService _marketService;
        private readonly IConfiguration _configuration;

        public TradingController(
            ITradingBotService tradingService,
            IMarketDataService marketService,
            IConfiguration configuration)
        {
            _tradingService = tradingService;
            _marketService = marketService;
            _configuration = configuration;
        }

        public async Task<IActionResult> Index()
        {
            var portfolio = await _tradingService.GetPortfolioAsync();
            var openTrades = await _tradingService.GetOpenTradesAsync();
            var tradeHistory = await _tradingService.GetTradeHistoryAsync(50);
            var allowedSymbols = _configuration
                .GetSection("TradingBot:AllowedSymbols")
                .Get<string[]>() ?? new[] { "BTCUSDT", "ETHUSDT" };

            ViewBag.Portfolio = portfolio;
            ViewBag.OpenTrades = openTrades;
            ViewBag.TradeHistory = tradeHistory;

            return View(new TradeViewModel
            {
                AccountBalance = portfolio.CurrentBalance,
                AvailableSymbols = allowedSymbols
                    .Select(symbol => symbol.Trim().ToUpperInvariant())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList()
            });
        }

        [HttpPost]
        public async Task<IActionResult> Execute(TradeViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return RedirectToAction(nameof(Index));
            }

            try
            {
                var trade = await _tradingService.ExecuteTradeAsync(
                    model.Symbol, model.Type, model.Quantity,
                    model.Strategy, model.StopLoss, model.TakeProfit);

                TempData["Success"] =
                    $"{model.Type} order executed for {model.Quantity} " +
                    $"{model.Symbol} at ${trade.EntryPrice:F2}";
            }
            catch (Exception ex)
            {
                TempData["Error"] = ex.Message;
            }

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        public async Task<IActionResult> CloseTrade(int id)
        {
            try
            {
                var trade = await _tradingService.CloseTradeAsync(id);
                if (trade != null)
                {
                    TempData["Success"] =
                        $"Trade #{id} closed. P&L: ${trade.ProfitLoss:F2}";
                }
                else
                {
                    TempData["Error"] = "Trade not found or already closed.";
                }
            }
            catch (Exception ex)
            {
                TempData["Error"] = ex.Message;
            }

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyImport(
            int id, [BindRequired] decimal entryPrice)
        {
            if (ModelState.TryGetValue(nameof(entryPrice), out var entryPriceState) &&
                entryPriceState.Errors.Count > 0)
            {
                TempData["Error"] = "Entry price must be greater than zero.";
                return RedirectToAction(nameof(Index));
            }

            try
            {
                var trade = await _tradingService.VerifyImportedTradeAsync(
                    id, entryPrice);
                TempData["Success"] =
                    "Verification recorded. Protection will be rearmed on the next sync if needed.";
            }
            catch (InvalidOperationException exception)
            {
                TempData["Error"] = exception.Message;
            }
            return RedirectToAction(nameof(Index));
        }

        [HttpGet]
        public async Task<IActionResult> GetPrice(string symbol)
        {
            var prices = await _marketService
                .GetPriceUpdatesAsync(new List<string> { symbol });
            return Json(prices.GetValueOrDefault(symbol, 0));
        }
    }
}