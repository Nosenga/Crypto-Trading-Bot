using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Threading;
using Binance.Net.Clients;
using Binance.Net.Enums;
using Binance.Net.Objects;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TradingBot.Core.Interfaces;
using TradingBot.Data;
using TradingBot.Models;

namespace TradingBot.Services;

public class BinanceBroker : IBrokerClient
{
    private const string BotOcoClientOrderIdPrefix = "TB-";

    private readonly ILogger<BinanceBroker> _logger;
    private readonly string _apiKey;
    private readonly string _apiSecret;
    private readonly bool _enableLiveOrders;
    private readonly bool _useTestnet;
    private readonly BinanceBackoffGate _backoffGate;
    private readonly ISafetyService _safety;
    private readonly IPriceFeed _priceFeed;
    private readonly ConcurrentDictionary<string, (decimal StepSize, decimal MinNotional, decimal TickSize)> _filters =
        new(StringComparer.OrdinalIgnoreCase);

    // Binance requires the symbol when cancelling or querying a Spot order.
    // This mapping is only retained while the application is running.
    private readonly ConcurrentDictionary<string, string> _orderSymbols = new();

    // Serializes order submissions. This is not a complete API rate limiter,
    // but it prevents simultaneous order submissions from this broker instance.
    private readonly SemaphoreSlim _rateLimiter = new(1, 1);

    public BinanceBroker(
        ILogger<BinanceBroker> logger,
        IConfiguration configuration,
        ISafetyService safety,
        IPriceFeed priceFeed)
        : this(logger, configuration, safety, priceFeed, BinanceBackoffGate.Shared)
    {
    }

    internal BinanceBroker(
        ILogger<BinanceBroker> logger,
        IConfiguration configuration,
        ISafetyService safety,
        IPriceFeed priceFeed,
        BinanceBackoffGate backoffGate)
    {
        _logger = logger;
        _safety = safety;
        _priceFeed = priceFeed;
        _backoffGate = backoffGate;

        _apiKey = configuration["TradingBot:Binance:ApiKey"]
            ?? throw new InvalidOperationException(
                "TradingBot:Binance:ApiKey is not configured.");

        _apiSecret = configuration["TradingBot:Binance:ApiSecret"]
            ?? throw new InvalidOperationException(
                "TradingBot:Binance:ApiSecret is not configured.");

        _enableLiveOrders = configuration.GetValue<bool>(
            "TradingBot:Binance:EnableLiveOrders");
        _useTestnet = configuration.GetValue<bool>(
            "TradingBot:Binance:UseTestnet", true);
    }

    private BinanceClient CreateClient()
    {
        _backoffGate.EnsureOpen();
        return new BinanceClient(new BinanceClientOptions
        {
            ApiCredentials = new BinanceApiCredentials(_apiKey, _apiSecret),
            SpotApiOptions = new BinanceApiClientOptions
            {
                AutoTimestamp = true,
                BaseAddress = _useTestnet
                    ? "https://testnet.binance.vision"
                    : "https://api.binance.com"
            }
        });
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

    public async Task<decimal> GetCurrentPriceAsync(string symbol)
    {
        var result = await GetCurrentPriceResultAsync(symbol);
        return result.GetPriceOrThrow(symbol);
    }

    internal async Task<PriceResult> GetCurrentPriceResultAsync(string symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol))
            return new PriceResult(PriceStatus.InvalidPayload, 0m, Error: "Symbol is required.");
        if (_backoffGate.TryGetRetryAfter(out var retryAfter))
            return PriceResult.RateLimited(retryAfter);

        try
        {
            var result = _priceFeed is BinancePriceFeed binanceFeed
                ? await binanceFeed.GetCurrentPriceResultAsync(symbol)
                : await WrapPriceFeedAsync(symbol);
            if (result.Status == PriceStatus.Ok && result.Price <= 0)
                return new PriceResult(PriceStatus.InvalidPayload, 0m,
                    Error: "Binance returned a non-positive price.");
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to retrieve Binance price for {Symbol}",
                symbol);
            return ex is BinanceRateLimitedException limited
                ? PriceResult.RateLimited(limited.RetryAfter)
                : new PriceResult(PriceStatus.Failed, 0m, Error: ex.Message);
        }
    }

    private async Task<PriceResult> WrapPriceFeedAsync(string symbol)
    {
        try
        {
            var price = await _priceFeed.GetCurrentPriceAsync(symbol);
            return price > 0
                ? PriceResult.Ok(price)
                : new PriceResult(PriceStatus.InvalidPayload, 0m,
                    Error: "Price feed returned a non-positive price.");
        }
        catch (BinanceRateLimitedException exception)
        {
            return PriceResult.RateLimited(exception.RetryAfter);
        }
        catch (Exception exception)
        {
            return new PriceResult(PriceStatus.Failed, 0m, Error: exception.Message);
        }
    }

    public async Task<decimal> GetAvailableBalanceAsync(string quoteCurrency)
    {
        try
        {
            using var client = CreateClient();

            var result = await client.SpotApi.Account.GetAccountInfoAsync();

            if (!result.Success)
            {
                if (RecordRateLimit(result.ResponseStatusCode,
                    result.ResponseHeaders, result.Error?.Message,
                    result.Error?.Code, out var retryAfter))
                    throw new BinanceRateLimitedException(
                        "Binance account request was rate limited.", retryAfter);
                _logger.LogWarning(
                    "Binance account request failed: {Error}",
                    result.Error?.Message);

                return 0m;
            }

            _backoffGate.RecordSuccess();

            var balance = result.Data.Balances.FirstOrDefault(b =>
                string.Equals(
                    b.Asset,
                    quoteCurrency,
                    StringComparison.OrdinalIgnoreCase));

            return balance?.Available ?? 0m;
        }
        catch (BinanceRateLimitedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to retrieve Binance balance for {Currency}",
                quoteCurrency);

            return 0m;
        }
    }

    public async Task<List<Trade>> GetOpenExchangePositionsAsync()
    {
        var trades = new List<Trade>();
        try
        {
            using var client = CreateClient();

            var ocoResult = await client.SpotApi.Trading.GetOpenOcoOrdersAsync();
            if (!ocoResult.Success)
            {
                if (RecordRateLimit(ocoResult.ResponseStatusCode,
                    ocoResult.ResponseHeaders, ocoResult.Error?.Message,
                    ocoResult.Error?.Code, out var retryAfter))
                    throw new BinanceRateLimitedException(
                        "Binance open OCO lookup was rate limited.", retryAfter);
                throw new InvalidOperationException(
                    $"Failed to fetch open OCO orders during reconciliation: " +
                    $"{ocoResult.Error?.Message ?? "unknown exchange error"}.");
            }

            var botOcoOrders = ocoResult.Data
                .Where(order => order.ListClientOrderId.StartsWith(
                    BotOcoClientOrderIdPrefix, StringComparison.Ordinal))
                .ToList();
            if (botOcoOrders.Count == 0)
                return trades;

            var openOrdersResult = await client.SpotApi.Trading.GetOpenOrdersAsync();
            if (!openOrdersResult.Success)
            {
                if (RecordRateLimit(openOrdersResult.ResponseStatusCode,
                    openOrdersResult.ResponseHeaders, openOrdersResult.Error?.Message,
                    openOrdersResult.Error?.Code, out var retryAfter))
                    throw new BinanceRateLimitedException(
                        "Binance open order lookup was rate limited.", retryAfter);
                throw new InvalidOperationException(
                    $"Failed to fetch open orders during reconciliation: " +
                    $"{openOrdersResult.Error?.Message ?? "unknown exchange error"}.");
            }

            foreach (var ocoOrder in botOcoOrders)
            {
                var orderLegs = openOrdersResult.Data
                    .Where(order => order.OrderListId == ocoOrder.Id &&
                        order.Side == OrderSide.Sell)
                    .ToList();
                if (orderLegs.Count == 0)
                {
                    _logger.LogWarning(
                        "Bot OCO list {ClientOrderId} has no open sell legs",
                        ocoOrder.ListClientOrderId);
                    continue;
                }

                var quantity = orderLegs.Min(order => order.QuantityRemaining);
                if (quantity <= 0)
                    continue;

                var currentPrice = await GetCurrentPriceAsync(ocoOrder.Symbol);
                if (currentPrice <= 0)
                {
                    _logger.LogError(
                        "Skipping reconciliation for {Symbol}: current price is unavailable",
                        ocoOrder.Symbol);
                    continue;
                }

                var stopLoss = orderLegs
                    .FirstOrDefault(order => order.StopPrice > 0)?.StopPrice;
                var takeProfit = orderLegs
                    .FirstOrDefault(order => order.StopPrice <= 0 && order.Price > 0)?.Price;

                trades.Add(new Trade
                {
                    Symbol = ocoOrder.Symbol,
                    Type = TradeType.Buy,
                    Quantity = quantity,
                    EntryPrice = currentPrice,
                    TotalValue = quantity * currentPrice,
                    StopLoss = stopLoss,
                    TakeProfit = takeProfit,
                    Status = TradeStatus.Executed,
                    ExecutedAt = ocoOrder.TransactionTime,
                    OcoListId = ocoOrder.ListClientOrderId,
                    Notes = $"Binance OCO {ocoOrder.Id}; " +
                        "entry price estimated at reconciliation"
                });
            }
        }
        catch (BinanceRateLimitedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reconcile open positions from Binance");
            throw;
        }

        return trades;
    }

    public async Task<string> PlaceOcoOrderAsync(
        string symbol, string side, decimal quantity,
        decimal stopPrice, decimal limitPrice,
        string? clientOrderId = null)
    {
        EnsureLiveOrdersAreEnabled();

        if (ParseOrderSide(side) != OrderSide.Sell)
            throw new InvalidOperationException(
                "OCO protection for a long Spot position must use the SELL side.");
        if (quantity <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(quantity), "Order quantity must be greater than zero.");
        if (stopPrice <= 0 || limitPrice <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(stopPrice), "OCO stop and limit prices must be greater than zero.");

        await EnsureFiltersLoadedAsync(symbol);
        var roundedQuantity = RoundQuantity(symbol, quantity);
        if (roundedQuantity != quantity)
            throw new InvalidOperationException(
                $"OCO quantity for {symbol} is not aligned with the exchange step size; " +
                $"rounded-down quantity would be {roundedQuantity}.");

        (stopPrice, limitPrice) =
            await NormalizeOcoPricesAsync(symbol, stopPrice, limitPrice);

        var currentPrice = await GetCurrentPriceAsync(symbol);
        if (currentPrice <= 0)
            throw new InvalidOperationException(
                $"Could not determine a valid current price for {symbol}.");
        if (stopPrice >= currentPrice || limitPrice <= currentPrice ||
            stopPrice >= limitPrice)
        {
            throw new InvalidOperationException(
                $"For a SELL OCO on {symbol}, stop price must be below current price " +
                "and limit price must be above it.");
        }

        ValidateNotional(symbol, quantity, currentPrice);
        var stopLimitPrice = RoundPriceDown(symbol, stopPrice * 0.999m);
        if (stopLimitPrice <= 0 || stopLimitPrice >= stopPrice)
        {
            throw new InvalidOperationException(
                $"Could not derive a valid stop-limit price for {symbol}.");
        }

        var listClientOrderId = clientOrderId ??
            $"{BotOcoClientOrderIdPrefix}{Guid.NewGuid():N}";

        await _rateLimiter.WaitAsync();
        try
        {
            using var client = CreateClient();
            Exception placementError;
            var outcomeUnknown = true;

            try
            {
                var result = await client.SpotApi.Trading.PlaceOcoOrderAsync(
                    symbol,
                    OrderSide.Sell,
                    quantity,
                    price: limitPrice,
                    stopPrice: stopPrice,
                    stopLimitPrice: stopLimitPrice,
                    stopLimitTimeInForce: TimeInForce.GoodTillCanceled,
                    listClientOrderId: listClientOrderId);

                if (result.Success)
                {
                    if (result.Data.ListStatusType == ListStatusType.Done)
                    {
                        throw new OcoPlacementOutcomeUnknownException(
                            listClientOrderId,
                            $"Binance OCO {listClientOrderId} completed before the trade could be reconciled.");
                    }

                    return listClientOrderId;
                }

                if (RecordRateLimit(result.ResponseStatusCode,
                    result.ResponseHeaders, result.Error?.Message,
                    result.Error?.Code, out var retryAfter))
                {
                    var statusCode = (int?)result.ResponseStatusCode ??
                        (result.Error?.Code == 418 ? 418 : 429);
                    if (statusCode == 418)
                        throw new OcoPlacementOutcomeUnknownException(
                            listClientOrderId,
                            "Binance returned HTTP 418 during OCO placement; order outcome is unknown.");
                    throw new OrderRejectedException(
                        $"Binance rejected the OCO before processing it (HTTP 429); retry after {retryAfter}.");
                }

                placementError = new InvalidOperationException(
                    $"Binance rejected the OCO order: {result.Error?.Message}");
                outcomeUnknown = result.Error?.Code is null or -1006 or -1007;
            }
            catch (OcoPlacementOutcomeUnknownException)
            {
                throw;
            }
            catch (OrderRejectedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                placementError = ex;
            }

            var reconciledClientOrderId = await ReconcileOcoPlacementAsync(
                client, listClientOrderId, placementError);
            if (reconciledClientOrderId != null)
            {
                _logger.LogWarning(
                    "Recovered Binance OCO {ClientOrderId} after an uncertain placement response",
                    listClientOrderId);
                return reconciledClientOrderId;
            }

            if (outcomeUnknown)
            {
                throw new OcoPlacementOutcomeUnknownException(
                    listClientOrderId,
                    $"Could not confirm whether Binance accepted OCO {listClientOrderId}.",
                    placementError);
            }

            throw new InvalidOperationException(
                $"Binance rejected the OCO order: {placementError.Message}",
                placementError);
        }
        finally
        {
            _rateLimiter.Release();
        }
    }

    private async Task<string?> ReconcileOcoPlacementAsync(
        BinanceClient client, string listClientOrderId, Exception placementError)
    {
        try
        {
            _backoffGate.EnsureOpen();
            var result = await client.SpotApi.Trading.GetOcoOrderAsync(
                listClientOrderId: listClientOrderId);
            if (result.Success)
            {
                if (result.Data.ListStatusType == ListStatusType.Done)
                {
                    throw new OcoPlacementOutcomeUnknownException(
                        listClientOrderId,
                        $"Binance OCO {listClientOrderId} completed before the trade could be reconciled.",
                        placementError);
                }

                return listClientOrderId;
            }

            if (result.Error?.Code == -2013)
                return null;

            throw new OcoPlacementOutcomeUnknownException(
                listClientOrderId,
                $"Could not determine the status of Binance OCO {listClientOrderId}: " +
                $"{result.Error?.Message}",
                placementError);
        }
        catch (OcoPlacementOutcomeUnknownException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OcoPlacementOutcomeUnknownException(
                listClientOrderId,
                $"Could not determine the status of Binance OCO {listClientOrderId}.",
                new AggregateException(placementError, ex));
        }
    }

    public async Task SyncOpenTradesAsync(AppDbContext db, ILogger logger)
    {
        var rearmRequests = new List<(Trade Trade, string ClientOrderId)>();
        var changesSaved = false;
        await _rateLimiter.WaitAsync();
        try
        {
            using var client = CreateClient();
            var openTrades = await db.Trades
                .Where(trade =>
                    trade.Status == TradeStatus.Executed &&
                        (trade.Notes == null ||
                         !trade.Notes.Contains("close=")) &&
                        trade.OcoListId != null)
                .ToListAsync();

            foreach (var trade in openTrades)
            {
                if (_backoffGate.IsClosed)
                    break;
                var importedUnverified =
                    ExchangePositionImporter.IsImportedUnverified(trade);
                if (trade.Notes?.Contains(
                    "OCO_REARM_PENDING:", StringComparison.Ordinal) == true)
                {
                    var rearmClientOrderId = trade.OcoListId;
                    if (string.IsNullOrEmpty(rearmClientOrderId))
                    {
                        logger.LogError(
                            "Trade #{Id} has a pending OCO rearm without an OCO list ID",
                            trade.Id);
                        continue;
                    }

                    var existingOco = await client.SpotApi.Trading.GetOcoOrderAsync(
                        listClientOrderId: rearmClientOrderId);
                    if (existingOco.Success)
                    {
                        trade.Notes = RemoveNoteValue(
                            trade.Notes, "OCO_REARM_PENDING");
                    }
                    else if (existingOco.Error?.Code == -2013)
                    {
                        if (!ExchangePositionImporter.TryQueueRearm(
                                    trade, rearmClientOrderId, rearmRequests))
                        {
                            logger.LogWarning(
                                "Skipping OCO rearm for imported trade #{Id} ({Symbol})",
                                trade.Id, trade.Symbol);
                        }
                    }
                    else
                    {
                        RecordRateLimit(existingOco.ResponseStatusCode,
                            existingOco.ResponseHeaders, existingOco.Error?.Message,
                            existingOco.Error?.Code, out _);
                        logger.LogWarning(
                            "Could not check replacement OCO {ClientOrderId} for trade #{Id}: {Error}",
                            rearmClientOrderId, trade.Id, existingOco.Error?.Message);
                    }

                    continue;
                }

                var ocoClientOrderId = trade.OcoListId;
                if (string.IsNullOrEmpty(ocoClientOrderId))
                    continue;

                var ocoResult = await client.SpotApi.Trading.GetOcoOrderAsync(
                    listClientOrderId: ocoClientOrderId);
                if (!ocoResult.Success)
                {
                    RecordRateLimit(ocoResult.ResponseStatusCode,
                        ocoResult.ResponseHeaders, ocoResult.Error?.Message,
                        ocoResult.Error?.Code, out _);
                    logger.LogWarning(
                        "Could not retrieve OCO for trade #{Id}: {Error}",
                        trade.Id, ocoResult.Error?.Message);
                    continue;
                }

                var filledSell = ocoResult.Data.OrderReports?
                    .FirstOrDefault(order =>
                        order.Side == OrderSide.Sell &&
                        order.QuantityFilled > 0);
                if (filledSell is null)
                {
                    if (ocoResult.Data.ListStatusType == ListStatusType.Done)
                    {
                        logger.LogWarning(
                            "OCO for trade #{Id} completed without a filled sell leg; " +
                            "leaving the trade open for review",
                            trade.Id);
                    }
                    continue;
                }
                if (ocoResult.Data.ListStatusType != ListStatusType.Done &&
                    filledSell.Status != OrderStatus.Filled)
                {
                    continue;
                }

                var fillsResult = await client.SpotApi.Trading.GetUserTradesAsync(
                    trade.Symbol,
                    orderId: filledSell.Id,
                    startTime: trade.ExecutedAt,
                    limit: 1000);
                if (!fillsResult.Success)
                {
                    RecordRateLimit(fillsResult.ResponseStatusCode,
                        fillsResult.ResponseHeaders, fillsResult.Error?.Message,
                        fillsResult.Error?.Code, out _);
                    logger.LogWarning(
                        "Could not retrieve OCO fills for trade #{Id}: {Error}",
                        trade.Id, fillsResult.Error?.Message);
                    continue;
                }

                var fills = fillsResult.Data
                    .Where(fill =>
                        fill.OrderListId == ocoResult.Data.Id &&
                        fill.OrderId == filledSell.Id &&
                        !fill.IsBuyer)
                    .ToList();
                var executedQuantity = fills.Sum(fill => fill.Quantity);
                if (executedQuantity <= 0)
                    continue;

                var currentQuantity = trade.Quantity;
                if (importedUnverified &&
                    executedQuantity < currentQuantity)
                {
                    logger.LogWarning(
                        "Leaving imported trade #{Id} ({Symbol}) unchanged after a partial OCO fill; " +
                        "replacement protection will not be placed",
                        trade.Id, trade.Symbol);
                    continue;
                }

                var quoteValue = fills.Sum(fill => fill.QuoteQuantity);
                if (quoteValue <= 0)
                    quoteValue = fills.Sum(fill => fill.Quantity * fill.Price);

                var exitPrice = quoteValue / executedQuantity;
                decimal exitFee = 0m;
                decimal quoteExitFee = 0m;
                foreach (var fill in fills)
                {
                    exitFee += await GetFeeInQuoteAsync(
                        trade.Symbol, fill.FeeAsset, fill.Fee, fill.Price, logger);
                    if (string.Equals(
                        fill.FeeAsset, "USDT", StringComparison.OrdinalIgnoreCase))
                    {
                        quoteExitFee += fill.Fee;
                    }
                }
                var closedAt = fills.Max(fill => fill.Timestamp);

                if (executedQuantity > currentQuantity)
                {
                    logger.LogError(
                        "OCO fill quantity {FilledQuantity} exceeds remaining trade quantity " +
                        "{TradeQuantity} for trade #{Id}; leaving it unchanged",
                        executedQuantity, currentQuantity, trade.Id);
                    continue;
                }

                var currentCostBasis = trade.TotalValue ??
                    trade.EntryPrice * currentQuantity;
                var previousExitFees = ReadNoteDecimal(
                    trade.Notes, "OCO_EXIT_FEE_TOTAL", 0m);
                var remainingEntryFees = ReadNoteDecimal(
                    trade.Notes,
                    "OCO_ENTRY_FEE_REMAINING",
                    Math.Max(trade.Fees - previousExitFees, 0m));
                var soldRatio = executedQuantity / currentQuantity;
                var allocatedCost = currentCostBasis * soldRatio;
                var allocatedEntryFees = remainingEntryFees * soldRatio;
                var partialProfitLoss =
                    quoteValue - allocatedCost - allocatedEntryFees - exitFee;
                var remainingQuantity = currentQuantity - executedQuantity;
                var totalClosedQuantity = ReadNoteDecimal(
                    trade.Notes, "OCO_CLOSED_QTY_TOTAL", 0m) + executedQuantity;
                var totalClosedQuote = ReadNoteDecimal(
                    trade.Notes, "OCO_CLOSED_QUOTE_TOTAL", 0m) + quoteValue;
                var totalClosedCost = ReadNoteDecimal(
                    trade.Notes, "OCO_CLOSED_COST_TOTAL", 0m) + allocatedCost;

                trade.ExitPrice = exitPrice;
                trade.ProfitLoss = (trade.ProfitLoss ?? 0m) + partialProfitLoss;
                trade.Fees += exitFee;
                trade.Notes = SetNoteValue(
                    trade.Notes, "OCO_ENTRY_FEE_REMAINING",
                    (remainingEntryFees - allocatedEntryFees)
                        .ToString(CultureInfo.InvariantCulture));
                trade.Notes = SetNoteValue(
                    trade.Notes, "OCO_EXIT_FEE_TOTAL",
                    (previousExitFees + exitFee)
                        .ToString(CultureInfo.InvariantCulture));
                trade.Notes = SetNoteValue(
                    trade.Notes, "OCO_CLOSED_QTY_TOTAL",
                    totalClosedQuantity.ToString(CultureInfo.InvariantCulture));
                trade.Notes = SetNoteValue(
                    trade.Notes, "OCO_CLOSED_QUOTE_TOTAL",
                    totalClosedQuote.ToString(CultureInfo.InvariantCulture));
                trade.Notes = SetNoteValue(
                    trade.Notes, "OCO_CLOSED_COST_TOTAL",
                    totalClosedCost.ToString(CultureInfo.InvariantCulture));
                trade.ExitPrice = totalClosedQuote / totalClosedQuantity;

                var isClosed = remainingQuantity <= 0m;
                if (isClosed)
                {
                    trade.Status = TradeStatus.Closed;
                    trade.ClosedAt = closedAt;
                    trade.Quantity = totalClosedQuantity;
                    trade.TotalValue = totalClosedCost;
                    trade.OcoListId = null;
                    trade.Notes =
                        $"{trade.Notes} | close={filledSell.Id} (Synced)";
                }
                else
                {
                    trade.Quantity = remainingQuantity;
                    trade.TotalValue = currentCostBasis - allocatedCost;
                    var replacementClientOrderId =
                        $"{BotOcoClientOrderIdPrefix}{Guid.NewGuid():N}";
                    if (!ExchangePositionImporter.TryQueueRearm(
                            trade, replacementClientOrderId, rearmRequests))
                    {
                        logger.LogWarning(
                            "Skipping OCO rearm for imported trade #{Id} ({Symbol}) after partial fill",
                            trade.Id, trade.Symbol);
                    }
                    else
                    {
                        trade.OcoListId = replacementClientOrderId;
                        trade.Notes = SetNoteValue(
                            trade.Notes, "OCO_REARM_PENDING", "1");
                    }
                }

                var portfolio = await db.Portfolio.FirstOrDefaultAsync();
                if (portfolio is not null)
                {
                    portfolio.CurrentBalance += quoteValue - quoteExitFee;
                    portfolio.RealizedPnL += partialProfitLoss;
                    if (isClosed && !importedUnverified)
                        portfolio.TotalTrades++;
                    if (isClosed && !importedUnverified &&
                        trade.ProfitLoss > 0)
                        portfolio.WinningTrades++;
                    else if (isClosed && !importedUnverified &&
                        trade.ProfitLoss < 0)
                        portfolio.LosingTrades++;
                    portfolio.LastUpdated = DateTime.UtcNow;
                }

                if (!importedUnverified &&
                    !string.IsNullOrEmpty(trade.Strategy))
                {
                    var strategy = await db.Strategies.FirstOrDefaultAsync(
                        item => item.Name == trade.Strategy);
                    if (strategy is not null)
                    {
                        if (isClosed)
                            strategy.TotalTrades++;
                        if (isClosed && trade.ProfitLoss > 0)
                            strategy.WinningTrades++;
                        else if (isClosed && trade.ProfitLoss < 0)
                            strategy.LosingTrades++;
                        strategy.TotalProfitLoss += partialProfitLoss;
                        strategy.LastExecutedAt = DateTime.UtcNow;
                    }
                }

                logger.LogInformation(
                    "OCO fill synced for trade #{Id} ({Symbol}): {FilledQuantity} sold, " +
                    "{RemainingQuantity} remaining",
                    trade.Id, trade.Symbol, executedQuantity, remainingQuantity);
            }

            await db.SaveChangesAsync();
            changesSaved = true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to sync open trades with Binance");
        }
        finally
        {
            _rateLimiter.Release();
        }

        if (!changesSaved)
            return;

        foreach (var (trade, clientOrderId) in rearmRequests)
        {
            if (!ExchangePositionImporter.ShouldRearm(trade))
            {
                logger.LogWarning(
                    "Skipping OCO rearm for imported trade #{Id} ({Symbol})",
                    trade.Id, trade.Symbol);
                continue;
            }

            if (trade.StopLoss is not > 0 || trade.TakeProfit is not > 0)
            {
                logger.LogCritical(
                    "Trade #{Id} ({Symbol}) has no valid stop/take-profit prices; " +
                    "its remaining quantity is not protected",
                    trade.Id, trade.Symbol);
                continue;
            }

            try
            {
                var placedClientOrderId = await PlaceOcoOrderAsync(
                    trade.Symbol,
                    "SELL",
                    trade.Quantity,
                    trade.StopLoss.Value,
                    trade.TakeProfit.Value,
                    clientOrderId);
                trade.Notes = RemoveNoteValue(
                    trade.Notes, "OCO_REARM_PENDING");
                trade.OcoListId = placedClientOrderId;
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                if (ex is OcoPlacementOutcomeUnknownException unknownPlacement)
                {
                    trade.OcoListId = unknownPlacement.ClientOrderId;
                    await db.SaveChangesAsync();
                }

                logger.LogCritical(
                    ex,
                    "Could not re-place OCO protection for remaining trade #{Id} ({Symbol})",
                    trade.Id, trade.Symbol);
            }
        }
    }

    public async Task<OcoCancellationResult> CancelOcoAsync(
        string symbol, string listClientOrderId)
    {
        await _rateLimiter.WaitAsync();
        try
        {
            using var client = CreateClient();
            try
            {
                var result = long.TryParse(listClientOrderId, out var orderListId)
                    ? await client.SpotApi.Trading.CancelOcoOrderAsync(
                        symbol, orderListId: orderListId)
                    : await client.SpotApi.Trading.CancelOcoOrderAsync(
                        symbol, listClientOrderId: listClientOrderId);

                if (result.Success)
                {
                    if (result.Data.OrderReports?.Any(order =>
                        order.Side == OrderSide.Sell &&
                        order.QuantityFilled > 0) == true)
                    {
                        return new OcoCancellationResult(
                            OcoCancellationStatus.AlreadyFilledOrExpired,
                            "The OCO cancellation response includes a filled sell leg.");
                    }

                    _logger.LogInformation(
                        "Successfully cancelled OCO {Id}", listClientOrderId);
                    return new OcoCancellationResult(
                        OcoCancellationStatus.Cancelled);
                }

                if (RecordRateLimit(result.ResponseStatusCode,
                    result.ResponseHeaders, result.Error?.Message,
                    result.Error?.Code, out var retryAfter))
                    return new OcoCancellationResult(
                        OcoCancellationStatus.FailedOrUnknown,
                        $"Binance rate limited OCO cancellation; retry after {retryAfter}.");

                return await ClassifyFailedOcoCancellationAsync(
                    client,
                    listClientOrderId,
                    $"Cancel request failed: {result.Error?.Message ?? "unknown exchange error"}");
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception, "Exception cancelling OCO {Id}", listClientOrderId);
                return await ClassifyFailedOcoCancellationAsync(
                    client,
                    listClientOrderId,
                    $"Cancel request outcome is unknown: {exception.Message}");
            }
        }
        catch (BinanceRateLimitedException exception)
        {
            return new OcoCancellationResult(
                OcoCancellationStatus.FailedOrUnknown,
                $"Binance cancellation was skipped during backoff: {exception.Message}");
        }
        finally
        {
            _rateLimiter.Release();
        }
    }

    private async Task<OcoCancellationResult> ClassifyFailedOcoCancellationAsync(
        BinanceClient client, string listClientOrderId, string reason)
    {
        try
        {
            _backoffGate.EnsureOpen();
            var status = await client.SpotApi.Trading.GetOcoOrderAsync(
                listClientOrderId: listClientOrderId);
            if (status.Success &&
                (status.Data.ListStatusType == ListStatusType.Done ||
                 status.Data.OrderReports?.Any(order =>
                     order.Side == OrderSide.Sell &&
                     order.QuantityFilled > 0) == true))
            {
                return new OcoCancellationResult(
                    OcoCancellationStatus.AlreadyFilledOrExpired,
                    $"{reason} Exchange reports the OCO is already complete.");
            }

            if (!status.Success)
            {
                RecordRateLimit(status.ResponseStatusCode,
                    status.ResponseHeaders, status.Error?.Message,
                    status.Error?.Code, out _);
                reason +=
                    $" OCO status could not be verified: {status.Error?.Message ?? "unknown exchange error"}";
            }
            else
            {
                reason +=
                    $" Exchange OCO status is {status.Data.ListStatusType}.";
            }
        }
        catch (Exception exception)
        {
            reason += $" OCO status lookup failed: {exception.Message}";
        }

        _logger.LogWarning(
            "Could not confirm cancellation of OCO {Id}: {Reason}",
            listClientOrderId, reason);
        return new OcoCancellationResult(
            OcoCancellationStatus.FailedOrUnknown, reason);
    }

    public Task<TradeFill> PlaceMarketOrderAsync(
        string symbol,
        string side,
        decimal quantity,
        string clientOrderId) =>
        PlaceMarketOrderAsyncCoreAsync(
            symbol, side, quantity, clientOrderId,
            allowWhenKillSwitchActive: false);

    public Task<TradeFill> PlaceClosingMarketOrderAsync(
        string symbol,
        string side,
        decimal quantity) =>
        PlaceMarketOrderAsyncCoreAsync(
            symbol, side, quantity, $"TB-{Guid.NewGuid():N}",
            allowWhenKillSwitchActive: true);

    private async Task<TradeFill> PlaceMarketOrderAsyncCoreAsync(
        string symbol,
        string side,
        decimal quantity,
        string clientOrderId,
        bool allowWhenKillSwitchActive)
    {
        OrderSide orderSide;
        decimal currentPrice;
        try
        {
            EnsureLiveOrdersAreEnabled();

            if (quantity <= 0)
                throw new ArgumentOutOfRangeException(
                    nameof(quantity),
                    "Order quantity must be greater than zero.");

            orderSide = ParseOrderSide(side);

            await EnsureFiltersLoadedAsync(symbol);
            quantity = RoundQuantity(symbol, quantity);
            if (quantity <= 0)
                throw new InvalidOperationException(
                    $"Quantity too small after rounding for {symbol}.");

            currentPrice = await GetCurrentPriceAsync(symbol);
            if (currentPrice <= 0)
                throw new InvalidOperationException(
                    $"Could not determine a valid current price for {symbol}.");

            ValidateNotional(symbol, quantity, currentPrice);

            // Optional pre-check for BUY orders on USDT pairs.
            // Binance still performs the authoritative balance and trade-rule checks.
            if (orderSide == OrderSide.Buy && symbol.EndsWith("USDT", StringComparison.OrdinalIgnoreCase))
            {
                var estimatedCost = quantity * currentPrice;
                var availableUsdt = await GetAvailableBalanceAsync("USDT");

                if (availableUsdt < estimatedCost)
                {
                    throw new InvalidOperationException(
                        $"Insufficient USDT balance. Estimated required: {estimatedCost:F8}; " +
                        $"available: {availableUsdt:F8}.");
                }
            }
        }
        catch (OrderRejectedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Nothing has been sent yet, so this is a definite rejection.
            throw new OrderRejectedException(ex.Message, ex);
        }

        await _rateLimiter.WaitAsync();

        try
        {
            if (_safety.IsKillSwitchActive && !allowWhenKillSwitchActive)
                throw new OrderRejectedException(
                    $"Kill switch is active: {_safety.KillSwitchReason ?? "operator panic stop"}");

            using var client = CreateClient();

            // Binance.Net v8.6.0 order is: symbol, side, type.
            _backoffGate.EnsureOpen();
            var result = await client.SpotApi.Trading.PlaceOrderAsync(
                symbol,
                orderSide,
                SpotOrderType.Market,
                quantity: quantity,
                newClientOrderId: clientOrderId,
                orderResponseType: OrderResponseType.Full);
            if (!result.Success)
            {
                if (RecordRateLimit(result.ResponseStatusCode,
                    result.ResponseHeaders, result.Error?.Message,
                    result.Error?.Code, out var retryAfter))
                {
                    var statusCode = (int?)result.ResponseStatusCode ??
                        (result.Error?.Code == 418 ? 418 : 429);
                    var rateLimitMessage = $"Binance rate limited the market order (HTTP {statusCode}).";
                    if (statusCode == 418)
                        throw new OrderOutcomeUnknownException(
                            $"{rateLimitMessage} The request may have reached Binance; outcome is unknown.");
                    throw new OrderRejectedException(
                        $"{rateLimitMessage} Rejected before processing; retry after {retryAfter}.");
                }
                _logger.LogWarning(
                    "Binance market order for {Symbol} failed: {Error}",
                    symbol,
                    result.Error?.Message);

                var message = $"Binance rejected the market order: {result.Error?.Message}";

                // -1006 / -1007 (or no code at all) mean "execution status unknown".
                // Any other error code is a definite rejection.
                if (result.Error?.Code is null or -1006 or -1007)
                    throw new OrderOutcomeUnknownException(message);

                throw new OrderRejectedException(message);
            }

            _backoffGate.RecordSuccess();

            var orderId = result.Data.Id.ToString();

            _orderSymbols[orderId] = symbol;

            _logger.LogInformation(
                "Placed Binance market order {OrderId} for {Symbol}",
                orderId,
                symbol);

            var totalFee = result.Data.Trades?.Sum(fill => fill.Fee) ?? 0m;
            var feeAsset = result.Data.Trades?.FirstOrDefault()?.FeeAsset ??
                symbol.Replace("USDT", "", StringComparison.OrdinalIgnoreCase);
            return new TradeFill(
                orderId,
                result.Data.QuantityFilled,
                result.Data.AverageFillPrice ?? currentPrice,
                totalFee,
                feeAsset);
        }
        catch (BinanceRateLimitedException ex)
        {
            throw new OrderRejectedException(
                $"Market order was not sent because Binance backoff is active: {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is not OrderRejectedException &&
                                   ex is not OrderOutcomeUnknownException)
        {
            // Timeout, dropped connection, or anything unclassified once the request
            // may have left the process: assume the order MAY exist.
            throw new OrderOutcomeUnknownException(
                $"Could not confirm whether the {symbol} market order was sent: {ex.Message}", ex);
        }
        finally
        {
            _rateLimiter.Release();
        }
    }

    public async Task<string> PlaceLimitOrderAsync(
        string symbol,
        string side,
        decimal quantity,
        decimal price)
    {
        EnsureLiveOrdersAreEnabled();

        if (_safety.IsKillSwitchActive)
            throw new InvalidOperationException(
                $"Kill switch is active: {_safety.KillSwitchReason ?? "operator panic stop"}");

        if (quantity <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(quantity),
                "Order quantity must be greater than zero.");

        if (price <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(price),
                "Limit price must be greater than zero.");

        var orderSide = ParseOrderSide(side);

        await EnsureFiltersLoadedAsync(symbol);
        quantity = RoundQuantity(symbol, quantity);
        if (quantity <= 0)
            throw new InvalidOperationException(
                $"Quantity too small after rounding for {symbol}.");

        ValidateNotional(symbol, quantity, price);

        // Optional pre-check for BUY orders on USDT pairs.
        if (orderSide == OrderSide.Buy && symbol.EndsWith("USDT", StringComparison.OrdinalIgnoreCase))
        {
            var estimatedCost = quantity * price;
            var availableUsdt = await GetAvailableBalanceAsync("USDT");

            if (availableUsdt < estimatedCost)
            {
                throw new InvalidOperationException(
                    $"Insufficient USDT balance. Required: {estimatedCost:F8}; " +
                    $"available: {availableUsdt:F8}.");
            }
        }

        await _rateLimiter.WaitAsync();

        try
        {
            using var client = CreateClient();

            // Binance.Net v8.6.0 order is: symbol, side, type.
            var result = await client.SpotApi.Trading.PlaceOrderAsync(
                symbol,
                orderSide,
                SpotOrderType.Limit,
                quantity: quantity,
                price: price,
                timeInForce: TimeInForce.GoodTillCanceled);

            if (!result.Success)
            {
                if (RecordRateLimit(result.ResponseStatusCode,
                    result.ResponseHeaders, result.Error?.Message,
                    result.Error?.Code, out var retryAfter))
                {
                    var statusCode = (int?)result.ResponseStatusCode ??
                        (result.Error?.Code == 418 ? 418 : 429);
                    if (statusCode == 418)
                        throw new OrderOutcomeUnknownException(
                            "Binance returned HTTP 418 during limit order placement; outcome is unknown.");
                    throw new OrderRejectedException(
                        $"Binance rejected the limit order with HTTP 429; retry after {retryAfter}.");
                }
                _logger.LogWarning(
                    "Binance limit order for {Symbol} was rejected: {Error}",
                    symbol,
                    result.Error?.Message);

                throw new InvalidOperationException(
                    $"Binance rejected the limit order: {result.Error?.Message}");
            }

            var orderId = result.Data.Id.ToString();

            // This was missing from your limit-order implementation.
            _orderSymbols[orderId] = symbol;

            _logger.LogInformation(
                "Placed Binance limit order {OrderId} for {Symbol}",
                orderId,
                symbol);

            return orderId;
        }
        finally
        {
            _rateLimiter.Release();
        }
    }

    public async Task<List<MarketData>> GetHistoricalCandlesAsync(
        string symbol,
        DateTime from,
        DateTime to,
        string timeframe = "1h")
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
                symbol,
                interval,
                startTime: from,
                endTime: to,
                limit: 1000);

            if (!result.Success)
            {
                _logger.LogWarning(
                    "Binance candle request for {Symbol} failed: {Error}",
                    symbol,
                    result.Error?.Message);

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
                Timestamp = k.OpenTime
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to retrieve historical candles for {Symbol}",
                symbol);

            return new List<MarketData>();
        }
    }

    public async Task<bool> CancelOrderAsync(string orderId)
    {
        try
        {
            if (!_orderSymbols.TryGetValue(orderId, out var symbol))
            {
                _logger.LogWarning(
                    "Cannot cancel Binance order {OrderId}: the symbol is unavailable.",
                    orderId);

                return false;
            }

            if (!long.TryParse(orderId, out var numericOrderId))
            {
                _logger.LogWarning(
                    "Cannot cancel Binance order {OrderId}: it is not numeric.",
                    orderId);

                return false;
            }

            using var client = CreateClient();

            var result = await client.SpotApi.Trading.CancelOrderAsync(
                symbol,
                orderId: numericOrderId);

            if (!result.Success)
            {
                RecordRateLimit(result.ResponseStatusCode,
                    result.ResponseHeaders, result.Error?.Message,
                    result.Error?.Code, out _);
                _logger.LogWarning(
                    "Failed to cancel Binance order {OrderId} for {Symbol}: {Error}",
                    orderId,
                    symbol,
                    result.Error?.Message);

                return false;
            }

            _orderSymbols.TryRemove(orderId, out _);

            return true;
        }
        catch (BinanceRateLimitedException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to cancel Binance order {OrderId}",
                orderId);

            return false;
        }
    }

    public async Task<object> GetOrderStatusAsync(string orderId)
    {
        try
        {
            if (!_orderSymbols.TryGetValue(orderId, out var symbol))
            {
                throw new InvalidOperationException(
                    $"Cannot retrieve order {orderId}: its Binance symbol is unavailable.");
            }

            if (!long.TryParse(orderId, out var numericOrderId))
            {
                throw new InvalidOperationException(
                    $"Order ID '{orderId}' is not a valid numeric Binance order ID.");
            }

            using var client = CreateClient();

            var result = await client.SpotApi.Trading.GetOrderAsync(
                symbol,
                orderId: numericOrderId);

            if (!result.Success)
            {
                if (RecordRateLimit(result.ResponseStatusCode,
                    result.ResponseHeaders, result.Error?.Message,
                    result.Error?.Code, out var retryAfter))
                    throw new BinanceRateLimitedException(
                        $"Binance order-status lookup was rate limited for {orderId}.", retryAfter);
                throw new InvalidOperationException(
                    $"Binance could not retrieve order {orderId}: {result.Error?.Message}");
            }

            _backoffGate.RecordSuccess();
            return result.Data;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to retrieve Binance status for order {OrderId}",
                orderId);

            throw;
        }
    }

    public async Task<TradeFill?> GetOrderByClientIdAsync(
        string symbol, string clientOrderId)
    {
        await _rateLimiter.WaitAsync();
        try
        {
            using var client = CreateClient();
            var result = await client.SpotApi.Trading.GetOrderAsync(
                symbol, origClientOrderId: clientOrderId);
            if (!result.Success)
            {
                if (RecordRateLimit(result.ResponseStatusCode,
                    result.ResponseHeaders, result.Error?.Message,
                    result.Error?.Code, out var retryAfter))
                    throw new BinanceRateLimitedException(
                        $"Binance order lookup was rate limited for {clientOrderId}.", retryAfter);
                if (result.Error?.Code == -2013)
                    return null;

                throw new InvalidOperationException(
                    $"Binance could not retrieve order {clientOrderId}: " +
                    $"{result.Error?.Message}");
            }

            _backoffGate.RecordSuccess();

            if (result.Data.Status != OrderStatus.Filled)
            {
                throw new InvalidOperationException(
                    $"Binance order {clientOrderId} is not fully filled " +
                    $"(status {result.Data.Status}); it remains pending.");
            }

            var fillsResult = await client.SpotApi.Trading.GetUserTradesAsync(
                symbol,
                orderId: result.Data.Id,
                startTime: result.Data.CreateTime,
                limit: 1000);
            if (!fillsResult.Success)
            {
                if (RecordRateLimit(fillsResult.ResponseStatusCode,
                    fillsResult.ResponseHeaders, fillsResult.Error?.Message,
                    fillsResult.Error?.Code, out var retryAfter))
                    throw new BinanceRateLimitedException(
                        $"Binance fill lookup was rate limited for {clientOrderId}.", retryAfter);
                throw new InvalidOperationException(
                    $"Binance could not retrieve fills for order {clientOrderId}: " +
                    $"{fillsResult.Error?.Message}");
            }

            var fills = fillsResult.Data
                .Where(fill => fill.OrderId == result.Data.Id)
                .ToList();
            var executedQuantity = fills.Sum(fill => fill.Quantity);
            var quoteValue = fills.Sum(fill => fill.QuoteQuantity);
            if (executedQuantity <= 0 || quoteValue <= 0)
            {
                throw new InvalidOperationException(
                    $"Binance returned no usable fills for completed order {clientOrderId}.");
            }

            return new TradeFill(
                result.Data.Id.ToString(),
                executedQuantity,
                quoteValue / executedQuantity,
                fills.Sum(fill => fill.Fee),
                fills.First().FeeAsset);
        }
        finally
        {
            _rateLimiter.Release();
        }
    }

    private static OrderSide ParseOrderSide(string side)
    {
        if (side.Equals("BUY", StringComparison.OrdinalIgnoreCase))
            return OrderSide.Buy;

        if (side.Equals("SELL", StringComparison.OrdinalIgnoreCase))
            return OrderSide.Sell;

        throw new ArgumentException(
            "Order side must be either BUY or SELL.",
            nameof(side));
    }

    private async Task<decimal> GetFeeInQuoteAsync(
        string symbol,
        string feeAsset,
        decimal fee,
        decimal fillPrice,
        ILogger logger)
    {
        if (string.Equals(feeAsset, "USDT", StringComparison.OrdinalIgnoreCase))
            return fee;

        var baseAsset = symbol.EndsWith(
            "USDT", StringComparison.OrdinalIgnoreCase)
            ? symbol[..^4]
            : string.Empty;
        if (string.Equals(feeAsset, baseAsset, StringComparison.OrdinalIgnoreCase))
            return fee * fillPrice;

        try
        {
            var feeAssetPrice = await GetCurrentPriceAsync($"{feeAsset}USDT");
            if (feeAssetPrice > 0)
                return fee * feeAssetPrice;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Could not convert {FeeAsset} commission to USDT for {Symbol}",
                feeAsset, symbol);
        }

        logger.LogWarning(
            "Could not convert {FeeAsset} commission to USDT for {Symbol}; " +
            "recording the fee amount without conversion",
            feeAsset, symbol);
        return fee;
    }

    private static decimal ReadNoteDecimal(
        string? notes, string key, decimal defaultValue)
    {
        if (string.IsNullOrEmpty(notes))
            return defaultValue;

        var match = System.Text.RegularExpressions.Regex.Match(
            notes, $@"{System.Text.RegularExpressions.Regex.Escape(key)}:([^| ]+)");
        return match.Success &&
               decimal.TryParse(
                   match.Groups[1].Value,
                   NumberStyles.Number,
                   CultureInfo.InvariantCulture,
                   out var value)
            ? value
            : defaultValue;
    }

    private static string SetNoteValue(
        string? notes, string key, string value)
    {
        var marker = $"{key}:{value}";
        if (string.IsNullOrEmpty(notes))
            return marker;

        var pattern =
            $@"{System.Text.RegularExpressions.Regex.Escape(key)}:[^| ]+";
        var regex = new System.Text.RegularExpressions.Regex(pattern);
        return regex.IsMatch(notes)
            ? regex.Replace(notes, marker, 1)
            : $"{notes} | {marker}";
    }

    private static string RemoveNoteValue(string? notes, string key)
    {
        if (string.IsNullOrEmpty(notes))
            return string.Empty;

        var pattern =
            $@"(?:^|\s*\|\s*){System.Text.RegularExpressions.Regex.Escape(key)}:[^| ]+";
        return System.Text.RegularExpressions.Regex.Replace(notes, pattern, "")
            .Trim(' ', '|');
    }

    private bool RecordRateLimit(
        HttpStatusCode? statusCode,
        IEnumerable<KeyValuePair<string, IEnumerable<string>>>? headers,
        string? message,
        int? errorCode,
        out TimeSpan retryAfter)
    {
        var rateLimited = _backoffGate.RecordRateLimit(
            statusCode, headers, message, out retryAfter, errorCode);
        if (rateLimited)
            _logger.LogCritical(
                "Binance rate limit hit (HTTP {StatusCode}); requests paused for {RetryAfter}",
                (int?)statusCode, retryAfter);
        return rateLimited;
    }

    private void EnsureLiveOrdersAreEnabled()
    {
        if (!_enableLiveOrders)
        {
            throw new InvalidOperationException(
                "Live Binance orders are disabled. " +
                "Set TradingBot:Binance:EnableLiveOrders to true only after explicit review.");
        }
    }
}

internal enum PriceStatus
{
    Ok,
    RateLimited,
    Failed,
    InvalidPayload
}

internal sealed record PriceResult(
    PriceStatus Status, decimal Price, TimeSpan? RetryAfter = null,
    string? Error = null)
{
    internal static PriceResult Ok(decimal price) =>
        price > 0
            ? new PriceResult(PriceStatus.Ok, price)
            : new PriceResult(PriceStatus.InvalidPayload, 0m,
                Error: "Price must be positive.");

    internal static PriceResult RateLimited(TimeSpan retryAfter) =>
        new(PriceStatus.RateLimited, 0m, retryAfter);

    internal decimal GetPriceOrThrow(string symbol) => Status switch
    {
        PriceStatus.Ok when Price > 0 => Price,
        PriceStatus.RateLimited => throw new BinanceRateLimitedException(
            $"Binance rate limited the price request for {symbol}.",
            RetryAfter ?? TimeSpan.Zero),
        _ => throw new InvalidOperationException(
            $"Could not retrieve a valid price for {symbol}: {Error ?? Status.ToString()}.")
    };
}

internal sealed class BinanceRateLimitedException : Exception
{
    public BinanceRateLimitedException(string message, TimeSpan retryAfter)
        : base(message) => RetryAfter = retryAfter;

    public TimeSpan RetryAfter { get; }
}

/// <summary>A process-wide Binance REST backoff shared by the broker and price feed.</summary>
internal sealed class BinanceBackoffGate
{
    private readonly object _sync = new();
    private readonly TimeProvider _timeProvider;
    private DateTimeOffset _blockedUntil;
    private int _consecutive429;
    private int _consecutive418;
    private long _periodId;

    internal static BinanceBackoffGate Shared { get; } = new(TimeProvider.System);

    internal BinanceBackoffGate(TimeProvider? timeProvider = null) =>
        _timeProvider = timeProvider ?? TimeProvider.System;

    internal long PeriodId
    {
        get { lock (_sync) return _periodId; }
    }

    internal bool IsClosed => TryGetRetryAfter(out _);

    internal bool TryGetRetryAfter(out TimeSpan retryAfter)
    {
        lock (_sync)
        {
            retryAfter = _blockedUntil - _timeProvider.GetUtcNow();
            if (retryAfter <= TimeSpan.Zero)
            {
                retryAfter = TimeSpan.Zero;
                _blockedUntil = default;
                return false;
            }
            return true;
        }
    }

    internal void EnsureOpen()
    {
        if (TryGetRetryAfter(out var retryAfter))
            throw new BinanceRateLimitedException(
                "Binance REST backoff is active.", retryAfter);
    }

    internal bool RecordRateLimit(
        HttpStatusCode? statusCode,
        IEnumerable<KeyValuePair<string, IEnumerable<string>>>? headers,
        string? errorMessage,
        out TimeSpan retryAfter,
        int? errorCode = null)
    {
        var status = (int?)statusCode ?? (errorCode == 418 ? 418 :
            errorCode == -1003 ? 429 : null);
        if (status is not (418 or 429))
        {
            retryAfter = TimeSpan.Zero;
            return false;
        }

        lock (_sync)
        {
            var now = _timeProvider.GetUtcNow();
            var headerDelay = ParseRetryAfter(headers, now);
            if (status == 418)
            {
                _consecutive418++;
                retryAfter = headerDelay ?? ParseBanEnd(errorMessage, now) ??
                    ExponentialBackoff(TimeSpan.FromMinutes(2), _consecutive418,
                        TimeSpan.FromMinutes(30));
            }
            else
            {
                _consecutive429++;
                retryAfter = headerDelay ?? ExponentialBackoff(
                    TimeSpan.FromSeconds(5), _consecutive429,
                    TimeSpan.FromMinutes(5));
            }

            if (retryAfter < TimeSpan.Zero)
                retryAfter = TimeSpan.Zero;
            var nextBlockedUntil = now + retryAfter;
            if (nextBlockedUntil > _blockedUntil)
            {
                _blockedUntil = nextBlockedUntil;
                _periodId++;
            }
            retryAfter = _blockedUntil - now;
            return true;
        }
    }

    internal void RecordSuccess()
    {
        lock (_sync)
        {
            if (_blockedUntil <= _timeProvider.GetUtcNow())
            {
                _blockedUntil = default;
                _consecutive429 = 0;
                _consecutive418 = 0;
            }
        }
    }

    private static TimeSpan ExponentialBackoff(
        TimeSpan initial, int attempt, TimeSpan cap)
    {
        var multiplier = Math.Pow(2, Math.Clamp(attempt - 1, 0, 30));
        return TimeSpan.FromMilliseconds(Math.Min(
            cap.TotalMilliseconds, initial.TotalMilliseconds * multiplier));
    }

    private static TimeSpan? ParseRetryAfter(
        IEnumerable<KeyValuePair<string, IEnumerable<string>>>? headers,
        DateTimeOffset now)
    {
        var value = headers?.FirstOrDefault(header =>
            header.Key.Equals("Retry-After", StringComparison.OrdinalIgnoreCase))
            .Value?.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (double.TryParse(value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out var seconds))
            return TimeSpan.FromSeconds(Math.Max(0, seconds));
        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var retryAt))
            return retryAt - now;
        return null;
    }

    private static TimeSpan? ParseBanEnd(string? message, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(message))
            return null;
        var match = System.Text.RegularExpressions.Regex.Match(
            message, @"banned until\s+(\d{13})",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!match.Success || !long.TryParse(match.Groups[1].Value, out var milliseconds))
            return null;
        try { return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) - now; }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}
