using Binance.Net;
using Binance.Net.Clients;
using Binance.Net.Enums;
using Binance.Net.Objects.Models.Spot;
using Binance.Net.Objects;
using Microsoft.Extensions.Configuration;
using TradingBot.Core.Interfaces;
using TradingBot.Models;

namespace TradingBot.Services
{
    public sealed class BinancePriceFeed : IPriceFeed
    {
        private readonly ILogger<BinancePriceFeed> _logger;
        private readonly string _apiKey;
        private readonly string _apiSecret;
        private readonly bool _useTestnet;
        private readonly BinanceBackoffGate _backoffGate;

        public BinancePriceFeed(ILogger<BinancePriceFeed> logger, IConfiguration configuration)
            : this(logger, configuration, BinanceBackoffGate.Shared)
        {
        }

        internal BinancePriceFeed(
            ILogger<BinancePriceFeed> logger,
            IConfiguration configuration,
            BinanceBackoffGate backoffGate)
        {
            _logger = logger;
            _backoffGate = backoffGate;
            _apiKey = configuration["TradingBot:Binance:ApiKey"] ?? string.Empty;
            _apiSecret = configuration["TradingBot:Binance:ApiSecret"] ?? string.Empty;
            _useTestnet = configuration.GetValue<bool>(
                "TradingBot:Binance:UseTestnet", true);
        }

        private BinanceClient CreateClient()
        {
            _backoffGate.EnsureOpen();
            return new BinanceClient(new BinanceClientOptions
            {
                ApiCredentials = string.IsNullOrEmpty(_apiKey) 
                    ? null 
                    : new BinanceApiCredentials(_apiKey, _apiSecret),
                SpotApiOptions = new BinanceApiClientOptions
                {
                    AutoTimestamp = true,
                    BaseAddress = _useTestnet
                        ? "https://testnet.binance.vision"
                        : "https://api.binance.com"
                }
            });
        }

        public async Task<decimal> GetCurrentPriceAsync(string symbol)
        {
            var result = await GetCurrentPriceResultAsync(symbol);
            return result.GetPriceOrThrow(symbol);
        }

        internal async Task<PriceResult> GetCurrentPriceResultAsync(string symbol)
        {
            if (string.IsNullOrWhiteSpace(symbol))
                return new PriceResult(PriceStatus.InvalidPayload, 0m,
                    Error: "Symbol is required.");

            if (_backoffGate.TryGetRetryAfter(out var retryAfter))
                return PriceResult.RateLimited(retryAfter);

            try
            {
                using var client = CreateClient();
                var result = await client.SpotApi.ExchangeData.GetPriceAsync(symbol);

                if (_backoffGate.RecordRateLimit(
                    result.ResponseStatusCode, result.ResponseHeaders,
                    result.Error?.Message, out retryAfter,
                    result.Error?.Code))
                {
                    _logger.LogWarning("Binance rate limited price fetch for {Symbol}; retry after {RetryAfter}", symbol, retryAfter);
                    return PriceResult.RateLimited(retryAfter);
                }

                if (!result.Success || result.Data.Price <= 0)
                {
                    _logger.LogWarning(
                        "Binance price request for {Symbol} failed: {Error}",
                        symbol, result.Error?.Message ?? "invalid price");
                    return new PriceResult(
                        result.Success ? PriceStatus.InvalidPayload : PriceStatus.Failed,
                        0m, Error: result.Error?.Message ?? "Price was non-positive.");
                }

                _backoffGate.RecordSuccess();
                return PriceResult.Ok(result.Data.Price);
            }
            catch (BinanceRateLimitedException exception)
            {
                return PriceResult.RateLimited(exception.RetryAfter);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to retrieve price for {Symbol}", symbol);
                return new PriceResult(PriceStatus.Failed, 0m, Error: ex.Message);
            }
        }

        public async Task<Dictionary<string, decimal>> GetTickersAsync(IEnumerable<string> symbols)
        {
            var result = new Dictionary<string, decimal>();
            var symbolList = symbols?.ToList() ?? new List<string>();
            if (symbolList.Count == 0) return result;

            try
            {
                using var client = CreateClient();
                var tickers = await client.SpotApi.ExchangeData.GetTickersAsync(symbolList);

                if (!tickers.Success)
                {
                    if (_backoffGate.RecordRateLimit(
                        tickers.ResponseStatusCode, tickers.ResponseHeaders,
                        tickers.Error?.Message, out _, tickers.Error?.Code))
                        return result;
                    _logger.LogWarning(
                        "Binance bulk ticker request failed: {Error}",
                        tickers.Error?.Message);
                    return result;
                }

                foreach (var t in tickers.Data)
                {
                    if (!string.IsNullOrEmpty(t.Symbol) && t.LastPrice > 0)
                        result[t.Symbol] = t.LastPrice;
                }
                _backoffGate.RecordSuccess();
            }
            catch (Exception ex)
            {
                if (ex is BinanceRateLimitedException)
                    return result;
                _logger.LogError(ex, "Failed to retrieve bulk tickers");
            }

            return result;
        }

        public async Task<List<MarketData>> GetHistoricalCandlesAsync(
            string symbol, DateTime from, DateTime to, string timeframe = "1h")
        {
            try
            {
                using var client = CreateClient();
                var interval = timeframe.ToLowerInvariant() switch
                {
                    "1m" => KlineInterval.OneMinute,
                    "5m" => KlineInterval.FiveMinutes,
                    "15m" => KlineInterval.FifteenMinutes,
                    "1h" => KlineInterval.OneHour,
                    "4h" => KlineInterval.FourHour,
                    "1d" => KlineInterval.OneDay,
                    _ => KlineInterval.OneHour
                };

                var result = await client.SpotApi.ExchangeData.GetKlinesAsync(
                    symbol, interval, startTime: from, endTime: to, limit: 1000);

                if (!result.Success)
                {
                    if (_backoffGate.RecordRateLimit(
                        result.ResponseStatusCode, result.ResponseHeaders,
                        result.Error?.Message, out _, result.Error?.Code))
                        return new List<MarketData>();
                    _logger.LogWarning(
                        "Binance klines for {Symbol} failed: {Error}",
                        symbol, result.Error?.Message);
                    return new List<MarketData>();
                }

                _backoffGate.RecordSuccess();
                return result.Data.Select(k => new MarketData
                {
                    Symbol = symbol,
                    Timeframe = timeframe.ToLowerInvariant(),
                    Open = k.OpenPrice,
                    High = k.HighPrice,
                    Low = k.LowPrice,
                    Close = k.ClosePrice,
                    Volume = k.Volume,
                    Timestamp = k.OpenTime,
                    CloseTime = k.CloseTime,
                    IsClosed = k.CloseTime <= DateTime.UtcNow,
                }).ToList();
            }
            catch (Exception ex)
            {
                if (ex is BinanceRateLimitedException)
                    return new List<MarketData>();
                _logger.LogError(ex, "Failed to retrieve klines for {Symbol}", symbol);
                return new List<MarketData>();
            }
        }

        public async Task<Dictionary<string, (decimal StepSize, decimal MinNotional, decimal TickSize)>> GetExchangeFiltersAsync(IEnumerable<string> symbols)
        {
            var filters = new Dictionary<string, (decimal, decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
            var symbolList = symbols.ToHashSet(StringComparer.OrdinalIgnoreCase);

            using var client = CreateClient();
            var result = await client.SpotApi.ExchangeData.GetExchangeInfoAsync();

            if (!result.Success)
            {
                if (_backoffGate.RecordRateLimit(
                    result.ResponseStatusCode, result.ResponseHeaders,
                    result.Error?.Message, out var retryAfter,
                    result.Error?.Code))
                    throw new BinanceRateLimitedException(
                        "Binance exchange information was rate limited.", retryAfter);
                throw new InvalidOperationException(
                    $"Failed to fetch Binance exchange filters: {result.Error?.Message}");
            }

            foreach (var symbolInfo in result.Data.Symbols.Where(s => symbolList.Contains(s.Name)))
            {
                var lotSizeFilter = symbolInfo.Filters
                    .OfType<BinanceSymbolLotSizeFilter>()
                    .FirstOrDefault();
                var priceFilter = symbolInfo.Filters
                    .OfType<BinanceSymbolPriceFilter>()
                    .FirstOrDefault();
                var notionalFilter = symbolInfo.Filters
                    .OfType<BinanceSymbolNotionalFilter>()
                    .FirstOrDefault();
                var minNotionalFilter = symbolInfo.Filters
                    .OfType<BinanceSymbolMinNotionalFilter>()
                    .FirstOrDefault();
                var minNotional = notionalFilter?.MinNotional
                    ?? minNotionalFilter?.MinNotional;

                if (lotSizeFilter == null ||
                    lotSizeFilter.StepSize <= 0 ||
                    priceFilter == null ||
                    priceFilter.TickSize <= 0 ||
                    minNotional == null ||
                    minNotional <= 0)
                {
                    throw new InvalidOperationException(
                        $"Binance exchange filters are incomplete for {symbolInfo.Name}.");
                }

                filters[symbolInfo.Name] = (
                    lotSizeFilter.StepSize,
                    minNotional.Value,
                    priceFilter.TickSize);
            }

            var missingSymbols = symbolList
                .Where(symbol => !filters.ContainsKey(symbol))
                .ToArray();
            if (missingSymbols.Length > 0)
            {
                throw new InvalidOperationException(
                    $"Binance exchange filters were not returned for: {string.Join(", ", missingSymbols)}.");
            }

            _backoffGate.RecordSuccess();
            return filters;
        }
    }
}
