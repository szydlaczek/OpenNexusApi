using Microsoft.Extensions.Options;
using OpenNexus.Platform.Events;

namespace OpenNexusApi.Operations;

public sealed class OutboxWorker(IServiceScopeFactory scopes, IOptions<OutboxOptions> options, ILogger<OutboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // A fresh scope on each pass prevents a failed transaction from
                // contaminating later attempts, including startup before migrations.
                using var scope = scopes.CreateScope();
                var relay = scope.ServiceProvider.GetRequiredService<OutboxRelay>();
                for (var i = 0; i < 100 && await relay.DispatchOneAsync(stoppingToken); i++) { }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception)
            {
                logger.LogWarning("Outbox relay unavailable. Persisted events will be retried.");
            }
            try { await Task.Delay(options.Value.PollIntervalMilliseconds, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }
}
