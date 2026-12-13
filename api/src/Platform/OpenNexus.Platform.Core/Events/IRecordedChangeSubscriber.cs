namespace OpenNexus.Platform.Core.Events;

// Created only after resolving the sealed notification ID against canonical source persistence.
public sealed record RecordedChangeDetails(Guid EventId, Guid? TenantId, string EntityType, Guid EntityId,
    string Operation, DateTimeOffset OccurredAt);

public interface IRecordedChangeSubscriber
{
    Task ReceiveAsync(RecordedChangeDetails change, CancellationToken cancellationToken);
}
