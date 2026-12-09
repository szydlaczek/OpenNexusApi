namespace OpenNexus.Platform.Domain;

public abstract class Entity
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    protected Entity() { }
    protected Entity(Guid id) => Id = DomainRules.Identifier(id, "id");
}

public abstract class TenantEntity : Entity
{
    public Guid TenantId { get; private set; }
    protected TenantEntity() { }
    protected TenantEntity(Guid tenantId) => TenantId = DomainRules.Identifier(tenantId, "tenant_id");
    protected TenantEntity(Guid tenantId, Guid id) : base(id) => TenantId = DomainRules.Identifier(tenantId, "tenant_id");
}

public interface IAggregateRoot;
