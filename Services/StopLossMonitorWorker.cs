using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace TradingBot.Services
{
    public sealed class StopLossMonitorWorker : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<StopLossMonitorWorker> _logger;
        private readonly BinanceBackoffGate _backoffGate;

        public StopLossMonitorWorker(
            IServiceProvider serviceProvider,
            ILogger<StopLossMonitorWorker> logger)
            : this(serviceProvider, logger, BinanceBackoffGate.Shared)
        {
        }

        internal StopLossMonitorWorker(
            IServiceProvider serviceProvider,
            ILogger<StopLossMonitorWorker> logger,
            BinanceBackoffGate backoffGate)
        {
            _serviceProvider = serviceProvider;
            _logger = logger;
            _backoffGate = backoffGate;
        }

        protected override async Task ExecuteAsync(
            CancellationToken stoppingToken)
        {
            _logger.LogInformation("StopLossMonitorWorker started.");
            long lastLoggedBackoffPeriod = 0;

            while (!stoppingToken.IsCancellationRequested)
            {
                if (_backoffGate.TryGetRetryAfter(out var retryAfter))
                {
                    var periodId = _backoffGate.PeriodId;
                    if (periodId != lastLoggedBackoffPeriod)
                    {
                        _logger.LogWarning(
                            "Stop-loss monitor skipped while Binance backoff is active for {RetryAfter}",
                            retryAfter);
                        lastLoggedBackoffPeriod = periodId;
                    }
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                    continue;
                }
                lastLoggedBackoffPeriod = 0;

                try
                {
                    using var scope = _serviceProvider.CreateScope();
                    var tradingService = scope.ServiceProvider
                        .GetRequiredService<ITradingBotService>();
                    await tradingService.CheckStopLossAndTakeProfitAsync();
                }
                catch (OperationCanceledException)
                    when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    _logger.LogError(
                        exception,
                        "Error in StopLossMonitorWorker cycle.");
                }

                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }

            _logger.LogInformation("StopLossMonitorWorker stopped.");
        }
    }
}
