using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace OpenNexus.Modules.Integrations.Services;

// Explicitly registered only in the disposable probe host.
internal sealed class IntegrationJobWorker(IntegrationJobDispatcher dispatcher, TimeProvider clock,
    ILogger<IntegrationJobWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                var page = await dispatcher.DispatchNextAsync(2, stoppingToken);
                if (page is null)
                {
                    logger.LogWarning("job_checkpoint_conflict");
                    delay = TimeSpan.FromSeconds(1);
                }
                else delay = page.Value.EndOfPass ? TimeSpan.FromSeconds(2) : TimeSpan.FromMilliseconds(250);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception)
            {
                if (stoppingToken.IsCancellationRequested) return;
                logger.LogWarning("job_dispatch_error");
                delay = TimeSpan.FromSeconds(5);
            }

            try { await Task.Delay(delay, clock, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }
}
