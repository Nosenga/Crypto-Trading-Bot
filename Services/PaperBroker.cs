using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using TradingBot.Core.Interfaces;
using TradingBot.Data;
using TradingBot.Models;

namespace TradingBot.Services
{
    public class PaperBroker : IBrokerClient
    {
        private readonly ISafetyService _safety;
        private readonly IPriceFeed _priceFeed;
        private readonly ConcurrentDictionary<string, (decimal StepSize, decimal MinNotional, decimal TickSize)> _filters =
            new(StringComparer.OrdinalIgnoreCase);

        public PaperBroker(ISafetyService safety, IPriceFeed priceFeed)
        {
            _safety = safety;
            _priceFeed = priceFeed;
        }

        // Simulated account balance (Paper trading keeps a separate balance
        // from your real DB).
        private decimal _paperBalance = 100000m;

        public async Task<decimal> GetCurrentPriceAsync(string symbol)
        {
            var result = await GetCurrentPriceResultAsync(symbol);
            return result.GetPriceOrThrow(symbol);
        }

        internal async Task<PriceResult> GetCurrentPriceResultAsync(string symbol)
        {
            if (_priceFeed is BinancePriceFeed binanceFeed)
                return await binanceFeed.GetCurrentPriceResultAsync(symbol);
            try
            {
                var price = await _priceFeed.GetCurrentPriceAsync(symbol);
                return price > 0 ? PriceResult.Ok(price) :
                    new PriceResult(PriceStatus.InvalidPayload, 0m,
                        Error: "Price feed returned a non-positive price.");
            }
            catch (BinanceRateLimitedException exception)
            {
                return PriceResult.RateLimited(exception.RetryAfter);
            }
            catch (Exception exception)
            {
                return new PriceResult(PriceStatus.Failed, 0m,
                    Error: exception.Message);
            }
        }

        public async Task RefreshFiltersAsync(IEnumerable<string> symbols)
        {
            var refreshedFilters = await _priceFeed.GetExchangeFiltersAsync(symbols);
            foreach (var filter in refreshedFilters)
                _filters[filter.Key] = filter.Value;
        }

        public Task InitializeAsync(IEnumerable<string> symbols) =>
            RefreshFiltersAsync(symbols);

        public async Task<decimal> NormalizeQuantityAsync(
            string symbol, decimal quantity)
        {
            if (quantity <= 0)
                throw new ArgumentOutOfRangeException(
                    nameof(quantity), "Order quantity must be greater than zero.");

            await EnsureFiltersLoadedAsync(symbol);
            return RoundQuantity(symbol, quantity);
        }

        public async Task<bool> MeetsMinNotionalAsync(
            string symbol, decimal quantity, decimal price)
        {
            if (quantity <= 0 || price <= 0)
                return false;

            await EnsureFiltersLoadedAsync(symbol);
            if (!_filters.TryGetValue(symbol, out var filter))
                throw new InvalidOperationException(
                    $"Exchange filters for {symbol} have not been loaded.");

            return quantity * price >= filter.MinNotional;
        }

        public async Task<(decimal StopPrice, decimal LimitPrice)> NormalizeOcoPricesAsync(
            string symbol, decimal stopPrice, decimal limitPrice)
        {
            if (stopPrice <= 0 || limitPrice <= 0)
                throw new ArgumentOutOfRangeException(
                    nameof(stopPrice), "OCO stop and limit prices must be greater than zero.");

            await EnsureFiltersLoadedAsync(symbol);
            return (RoundPriceUp(symbol, stopPrice), RoundPriceDown(symbol, limitPrice));
        }

        private async Task EnsureFiltersLoadedAsync(string symbol)
        {
            if (!_filters.ContainsKey(symbol))
                await RefreshFiltersAsync(new[] { symbol });
        }

        private decimal RoundQuantity(string symbol, decimal quantity)
        {
            if (!_filters.TryGetValue(symbol, out var filter))
                throw new InvalidOperationException(
                    $"Exchange filters for {symbol} have not been loaded.");

            if (filter.StepSize <= 0)
                throw new InvalidOperationException(
                    $"Exchange filter for {symbol} has an invalid step size.");

            var steps = Math.Floor(quantity / filter.StepSize);
            return steps * filter.StepSize;
        }

        private decimal RoundPriceDown(string symbol, decimal price)
        {
            if (!_filters.TryGetValue(symbol, out var filter) || filter.TickSize <= 0)
                throw new InvalidOperationException(
                    $"Exchange price tick for {symbol} is unavailable.");

            return Math.Floor(price / filter.TickSize) * filter.TickSize;
        }

        private decimal RoundPriceUp(string symbol, decimal price)
        {
            if (!_filters.TryGetValue(symbol, out var filter) || filter.TickSize <= 0)
                throw new InvalidOperationException(
                    $"Exchange price tick for {symbol} is unavailable.");

            return Math.Ceiling(price / filter.TickSize) * filter.TickSize;
        }

        private void ValidateNotional(string symbol, decimal quantity, decimal price)
        {
            if (!_filters.TryGetValue(symbol, out var filter))
                throw new InvalidOperationException(
                    $"Exchange filters for {symbol} have not been loaded.");

            var notional = quantity * price;
            if (notional < filter.MinNotional)
            {
                throw new InvalidOperationException(
                    $"Order notional (${notional:F2}) is below the minimum required " +
                    $"(${filter.MinNotional}) for {symbol}.");
            }
        }

        public Task<List<MarketData>> GetHistoricalCandlesAsync(
            string symbol, DateTime from, DateTime to, string timeframe = "1h")
        {
            // Phase 2: replace with real Binance klines via MarketDataService.
            // Returning empty is honest — the old code returned fake data.
            return Task.FromResult(new List<MarketData>());
        }

        public Task<decimal> GetAvailableBalanceAsync(string quoteCurrency)
        {
            return Task.FromResult(_paperBalance);
        }

        public async Task<TradeFill> PlaceMarketOrderAsync(
            string symbol, string side, decimal quantity, string clientOrderId)
        {
            try
            {
                if (_safety.IsKillSwitchActive)
                    throw new InvalidOperationException(
                        $"Kill switch is active: {_safety.KillSwitchReason ?? "operator panic stop"}");

                if (quantity <= 0)
                    throw new ArgumentOutOfRangeException(
                        nameof(quantity), "Order quantity must be greater than zero.");

                await EnsureFiltersLoadedAsync(symbol);
                quantity = RoundQuantity(symbol, quantity);
                if (quantity <= 0)
                    throw new InvalidOperationException(
                        $"Quantity too small after rounding for {symbol}.");

                var price = await GetCurrentPriceAsync(symbol);
                if (price <= 0)
                    throw new InvalidOperationException(
                        $"Could not determine a valid current price for {symbol}.");

                ValidateNotional(symbol, quantity, price);

                var fee = quantity * 0.001m;
                return new TradeFill(
                    clientOrderId,
                    quantity,
                    price,
                    fee,
                    symbol.Replace("USDT", "", StringComparison.OrdinalIgnoreCase));
            }
            catch (OrderRejectedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Paper orders never leave the process, so any failure is a rejection.
                throw new OrderRejectedException(ex.Message, ex);
            }
        }

        public async Task<TradeFill> PlaceClosingMarketOrderAsync(
            string symbol, string side, decimal quantity)
        {
            if (quantity <= 0)
                throw new ArgumentOutOfRangeException(
                    nameof(quantity), "Order quantity must be greater than zero.");

            await EnsureFiltersLoadedAsync(symbol);
            var roundedQuantity = RoundQuantity(symbol, quantity);
            if (roundedQuantity <= 0)
                throw new InvalidOperationException(
                    $"Quantity too small after rounding for {symbol}.");
            quantity = roundedQuantity;

            var price = await GetCurrentPriceAsync(symbol);
            if (price <= 0)
                throw new InvalidOperationException(
                    $"Could not determine a valid current price for {symbol}.");

            ValidateNotional(symbol, quantity, price);

            var fee = quantity * price * 0.001m;
            return new TradeFill(
                Guid.NewGuid().ToString(), quantity, price, fee, "USDT");
        }

        public async Task<string> PlaceLimitOrderAsync(
            string symbol, string side, decimal quantity, decimal price)
        {
            if (_safety.IsKillSwitchActive)
                throw new InvalidOperationException(
                    $"Kill switch is active: {_safety.KillSwitchReason ?? "operator panic stop"}");

            if (quantity <= 0)
                throw new ArgumentOutOfRangeException(
                    nameof(quantity), "Order quantity must be greater than zero.");

            if (price <= 0)
                throw new ArgumentOutOfRangeException(
                    nameof(price), "Limit price must be greater than zero.");

            await EnsureFiltersLoadedAsync(symbol);
            quantity = RoundQuantity(symbol, quantity);
            if (quantity <= 0)
                throw new InvalidOperationException(
                    $"Quantity too small after rounding for {symbol}.");

            ValidateNotional(symbol, quantity, price);

            var orderId = Guid.NewGuid().ToString();
            return orderId;
        }

        public Task<List<Trade>> GetOpenExchangePositionsAsync() =>
            Task.FromResult(new List<Trade>());

        public Task<string> PlaceOcoOrderAsync(
            string symbol, string side, decimal quantity,
            decimal stopPrice, decimal limitPrice,
            string? clientOrderId = null)
        {
            if (_safety.IsKillSwitchActive)
                throw new InvalidOperationException(
                    $"Kill switch is active: {_safety.KillSwitchReason ?? "operator panic stop"}");

            return Task.FromResult(clientOrderId ?? $"PAPER_OCO_{Guid.NewGuid()}");
        }

        public Task SyncOpenTradesAsync(AppDbContext db, ILogger logger) =>
            Task.CompletedTask;

        public Task<bool> CancelOrderAsync(string orderId)
        {
            return Task.FromResult(true);
        }

        public Task<OcoCancellationResult> CancelOcoAsync(
            string symbol, string listClientOrderId)
        {
            return Task.FromResult(new OcoCancellationResult(
                OcoCancellationStatus.Cancelled));
        }

        public Task<object> GetOrderStatusAsync(string orderId)
        {
            return Task.FromResult<object>(new
            {
                Id = orderId,
                Status = "FILLED",
                ExecutedQuantity = 0m,
                Price = 0m
            });
        }

        public Task<TradeFill?> GetOrderByClientIdAsync(
            string symbol, string clientOrderId) =>
            Task.FromResult<TradeFill?>(null);
    }
}
