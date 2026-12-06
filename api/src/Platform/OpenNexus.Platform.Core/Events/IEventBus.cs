namespace OpenNexus.Platform.Core.Events;

public interface IEventBus
{
    Task PublishAsync<TEvent>(TEvent message, CancellationToken cancellationToken = default)
        where TEvent : notnull;
}

public interface IEventHandler<in TEvent> where TEvent : notnull
{
    Task HandleAsync(TEvent message, CancellationToken cancellationToken);
}
