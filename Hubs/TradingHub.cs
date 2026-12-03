// Hubs/TradingHub.cs
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using TradingBot.Services;

namespace TradingBot.Hubs
{
    [Authorize]
    public class TradingHub : Hub
    {
        private readonly IMarketDataService _marketDataService;
        private readonly ITradingBotService _tradingService;
        private readonly HashSet<string> _allowedSymbols;

        public TradingHub(
            IMarketDataService marketDataService,
            ITradingBotService tradingService,
            IConfiguration configuration)
        {
            _marketDataService = marketDataService;
            _tradingService = tradingService;
            _allowedSymbols = (configuration
                .GetSection("TradingBot:AllowedSymbols")
                .Get<string[]>() ?? new[] { "BTCUSDT", "ETHUSDT" })
                .Where(symbol => !string.IsNullOrWhiteSpace(symbol))
                .Select(symbol => symbol.Trim().ToUpperInvariant())
                .ToHashSet(StringComparer.Ordinal);
        }

        public async Task SubscribeSymbol(string symbol)
        {
            if (string.IsNullOrWhiteSpace(symbol))
                throw new HubException("A symbol is required.");

            var normalizedSymbol = symbol.Trim().ToUpperInvariant();
            if (!_allowedSymbols.Contains(normalizedSymbol))
                throw new HubException(
                    $"Symbol {normalizedSymbol} is not allowed.");

            await Groups.AddToGroupAsync(
                Context.ConnectionId, $"symbol_{normalizedSymbol}");
        }

        public async Task UnsubscribeSymbol(string symbol)
        {
            await Groups.RemoveFromGroupAsync(
                Context.ConnectionId, $"symbol_{symbol.Trim().ToUpperInvariant()}");
        }

        public async Task GetLatestPrice(string symbol)
        {
            var prices = await _marketDataService
                .GetPriceUpdatesAsync(new List<string> { symbol });
            await Clients.Caller.SendAsync(
                "PriceUpdate", symbol, prices.GetValueOrDefault(symbol));
        }

        public override async Task OnConnectedAsync()
        {
            await Clients.Caller.SendAsync("Connected",
                new { ConnectionId = Context.ConnectionId });
            await base.OnConnectedAsync();
        }
    }
}