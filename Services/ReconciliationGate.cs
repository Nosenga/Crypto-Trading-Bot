using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using TradingBot.Core.Interfaces;
using TradingBot.Data;
using TradingBot.Models;

namespace TradingBot.Services;

public enum ReconciliationState
{
    NotRun,
    Reconciled,
    Failed
}

public sealed class ReconciliationGate
{
    private int _state;

    public ReconciliationGate()
    {
    }

    internal ReconciliationGate(ReconciliationState initialState) =>
        _state = (int)initialState;

    public ReconciliationState GetState() =>
        (ReconciliationState)Volatile.Read(ref _state);

    public bool IsOpen => GetState() == ReconciliationState.Reconciled;

    internal void MarkReconciled() =>
        Volatile.Write(ref _state, (int)ReconciliationState.Reconciled);

    internal void MarkFailed() =>
        Volatile.Write(ref _state, (int)ReconciliationState.Failed);

    internal async Task<bool> RunStartupAsync(
        bool isLive, Func<Task> reconcile, ILogger logger)
    {
        if (!isLive)
        {
            MarkReconciled();
            return true;
        }

        return await TryReconcileAsync(reconcile, logger);
    }

    internal async Task<bool> TryReconcileAsync(
        Func<Task> reconcile, ILogger logger)
    {
        try
        {
            await reconcile();
            MarkReconciled();
            return true;
        }
        catch (BinanceRateLimitedException exception)
        {
            MarkFailed();
            logger.LogWarning(
                exception,
                "Startup exchange reconciliation was rate limited; buys remain disabled");
            return false;
        }
        catch (Exception exception)
        {
            MarkFailed();
            logger.LogError(
                exception,
                "Startup exchange reconciliation failed; buys remain disabled");
            return false;
        }
    }
}

internal static class ExchangePositionImporter
{
    internal const string ImportedUnverifiedMarker = "IMPORTED_UNVERIFIED";

    internal static bool IsImportedUnverified(Trade trade) =>
        trade.Notes?.Contains(
            ImportedUnverifiedMarker, StringComparison.Ordinal) == true;

    internal static string? RemoveImportedMarker(string? notes)
    {
        if (string.Equals(
                notes, ImportedUnverifiedMarker, StringComparison.Ordinal))
            return null;

        var markerSuffix = $" | {ImportedUnverifiedMarker}";
        return notes?.EndsWith(markerSuffix, StringComparison.Ordinal) == true
            ? notes[..^markerSuffix.Length]
            : notes;
    }

    internal static bool ShouldRearm(Trade trade) =>
        !IsImportedUnverified(trade);

    internal static bool TryQueueRearm(
        Trade trade,
        string clientOrderId,
        ICollection<(Trade Trade, string ClientOrderId)> requests)
    {
        if (!ShouldRearm(trade))
            return false;

        requests.Add((trade, clientOrderId));
        return true;
    }

    internal static Task ImportAsync(
        AppDbContext db, IBrokerClient broker, ILogger logger) =>
        ImportAsync(db, broker.GetOpenExchangePositionsAsync, logger);

    internal static async Task ImportAsync(
        AppDbContext db,
        Func<Task<List<Trade>>> getExchangePositions,
        ILogger logger)
    {
        var exchangePositions = await getExchangePositions();
        var dbPositions = await db.Trades
            .Where(trade => trade.Status == TradeStatus.Executed)
            .ToListAsync();
        var importedPosition = false;

        foreach (var exchangePosition in exchangePositions)
        {
            var ocoListId = exchangePosition.OcoListId;
            if (string.IsNullOrEmpty(ocoListId))
            {
                logger.LogWarning(
                    "Skipping exchange position {Symbol}: its OCO list ID is missing",
                    exchangePosition.Symbol);
                continue;
            }

            var alreadyTracked = dbPositions.Any(trade =>
                trade.OcoListId == ocoListId);
            if (alreadyTracked)
                continue;

            var ambiguousExistingPosition = dbPositions.Any(trade =>
                trade.Symbol == exchangePosition.Symbol &&
                trade.OcoListId == null);
            if (ambiguousExistingPosition)
            {
                logger.LogWarning(
                    "Exchange position {Symbol} has a bot OCO, but an unmarked DB position already exists; " +
                    "skipping automatic import to avoid duplicating a position",
                    exchangePosition.Symbol);
                continue;
            }

            exchangePosition.SignalSource = "Imported";
            exchangePosition.Strategy = null;
            exchangePosition.StrategyId = null;
            exchangePosition.Notes = string.IsNullOrWhiteSpace(exchangePosition.Notes)
                ? ImportedUnverifiedMarker
                : $"{exchangePosition.Notes} | {ImportedUnverifiedMarker}";
            logger.LogWarning(
                "Importing orphaned bot OCO position {Symbol} from Binance; entry price is estimated",
                exchangePosition.Symbol);
            db.Trades.Add(exchangePosition);
            dbPositions.Add(exchangePosition);
            importedPosition = true;
        }

        if (importedPosition)
            await db.SaveChangesAsync();
    }
}

internal sealed class ReconciliationRetryWorker : BackgroundService
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(60);

    private readonly ReconciliationGate _gate;
    private readonly Func<CancellationToken, Task> _reconcile;
    private readonly ILogger<ReconciliationRetryWorker> _logger;
    private readonly BinanceBackoffGate _backoffGate;
    private readonly TimeSpan _retryInterval;

    public ReconciliationRetryWorker(
        IServiceScopeFactory scopeFactory,
        ReconciliationGate gate,
        ILogger<ReconciliationRetryWorker> logger)
        : this(
            gate,
            async cancellationToken =>
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var broker = scope.ServiceProvider.GetRequiredService<IBrokerClient>();
                await ExchangePositionImporter.ImportAsync(db, broker, logger);
            },
            logger,
            BinanceBackoffGate.Shared,
            RetryInterval)
    {
    }

    internal ReconciliationRetryWorker(
        ReconciliationGate gate,
        Func<CancellationToken, Task> reconcile,
        ILogger<ReconciliationRetryWorker> logger,
        BinanceBackoffGate backoffGate,
        TimeSpan retryInterval)
    {
        _gate = gate;
        _reconcile = reconcile;
        _logger = logger;
        _backoffGate = backoffGate;
        _retryInterval = retryInterval;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (_gate.GetState() == ReconciliationState.Reconciled)
                return;

            if (_gate.GetState() != ReconciliationState.Failed)
            {
                await Task.Delay(_retryInterval, stoppingToken);
                continue;
            }

            await Task.Delay(_retryInterval, stoppingToken);
            if (_gate.GetState() == ReconciliationState.Reconciled)
                return;

            if (_backoffGate.TryGetRetryAfter(out var retryAfter))
            {
                var delay = retryAfter > _retryInterval
                    ? retryAfter
                    : _retryInterval;
                _logger.LogInformation(
                    "Reconciliation retry deferred by Binance backoff for {RetryAfter}",
                    retryAfter);
                await Task.Delay(delay, stoppingToken);
                continue;
            }

            _logger.LogInformation("Retrying startup exchange reconciliation");
            await _gate.TryReconcileAsync(
                () => _reconcile(stoppingToken), _logger);
        }
    }
}
