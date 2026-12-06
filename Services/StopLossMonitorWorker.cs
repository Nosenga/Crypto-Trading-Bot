using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace TradingBot.Services
{
    public sealed class StopLossMonitorWorker : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<StopLossMonitorWorker> _logger;

        public StopLossMonitorWorker(
            IServiceProvider serviceProvider,
            ILogger<StopLossMonitorWorker> logger)
        {
            _serviceProvider = serviceProvider;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(
            CancellationToken stoppingToken)
        {
            _logger.LogInformation("StopLossMonitorWorker started.");

            while (!stoppingToken.IsCancellationRequested)
            {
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
