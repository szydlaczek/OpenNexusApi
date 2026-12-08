using OpenNexus.Platform.Core.Events;

namespace OpenNexus.Platform.Persistence.Operations;

public sealed class AuditEntry
{
    private AuditEntry() { }
    public Guid Id { get; private set; }
    public Guid? TenantId { get; private set; }
    public string EntityType { get; private set; } = null!;
    public Guid EntityId { get; private set; }
    public string Operation { get; private set; } = null!;
    public DateTimeOffset OccurredAt { get; private set; }
    public string? ActorIssuer { get; private set; }
    public string? ActorSubject { get; private set; }
    public string CorrelationId { get; private set; } = null!;
    public string[] ChangedProperties { get; private set; } = [];

    public static AuditEntry Create(Guid? tenantId, string entityType, Guid entityId, string operation,
        string[] changedProperties, AuditActor actor) => new()
    {
        Id = Guid.NewGuid(), TenantId = tenantId, EntityType = entityType, EntityId = entityId,
        Operation = operation, OccurredAt = DateTimeOffset.UtcNow, ActorIssuer = actor.Issuer,
        ActorSubject = actor.Subject, CorrelationId = actor.CorrelationId, ChangedProperties = changedProperties
    };
}
