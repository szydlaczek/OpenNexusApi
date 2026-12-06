using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Platform.Core.Events;

namespace OpenNexus.Platform.Events;

// Request-scoped, sequential delivery. Durable integrations need a transactional outbox.
public sealed class InProcessEventBus(IServiceProvider services) : IEventBus
{
    public async Task PublishAsync<TEvent>(TEvent message, CancellationToken cancellationToken = default)
        where TEvent : notnull
    {
        foreach (var handler in services.GetServices<IEventHandler<TEvent>>())
        {
            await handler.HandleAsync(message, cancellationToken);
        }
    }
}
