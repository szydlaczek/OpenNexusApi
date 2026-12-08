using Microsoft.EntityFrameworkCore;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Domain;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Persistence.Operations;

namespace OpenNexus.Platform.Persistence;

public abstract class TenantDbContext(DbContextOptions options, ITenantContext tenantContext, IAuditActor? actor = null) : DbContext(options)
{
    protected Guid CurrentTenantId => tenantContext.RequiredTenantId;
    private readonly List<object> generated = [];

    protected override void OnModelCreating(ModelBuilder modelBuilder) => OperationsDbContext.Map(modelBuilder, true);

    protected virtual Guid? AuditTenantId(Entity entity) => entity is TenantEntity tenant ? tenant.TenantId
        : throw new InvalidOperationException("Global entity audit attribution must be configured by its owning context.");

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        try
        {
            PrepareChanges();
            var result = base.SaveChanges(acceptAllChangesOnSuccess);
            generated.Clear();
            return result;
        }
        catch { DetachGenerated(); throw; }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        try
        {
            PrepareChanges();
            var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            generated.Clear();
            return result;
        }
        catch { DetachGenerated(); throw; }
    }

    private void PrepareChanges()
    {
        if (ChangeTracker.Entries<AuditEntry>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Audit entries are append-only.");
        var changes = ChangeTracker.Entries<Entity>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToArray();
        var now = DateTimeOffset.UtcNow;
        var currentActor = actor?.Current ?? AuditActor.System;
        foreach (var entry in changes)
        {
            if (entry.Entity is TenantEntity entity)
            {
                var tenantId = CurrentTenantId;
                if (entity.TenantId != tenantId || (entry.State != EntityState.Added &&
                    entry.Property(nameof(TenantEntity.TenantId)).OriginalValue is Guid original && original != tenantId))
                    throw new InvalidOperationException("Cross-tenant writes are forbidden.");
            }

            if (entry.State == EntityState.Added)
            {
                entry.Property(value => value.CreatedAt).CurrentValue = now;
            }
            else
            {
                entry.Property(entity => entity.CreatedAt).IsModified = false;
            }

            entry.Property(value => value.UpdatedAt).CurrentValue = now;

            var operation = entry.State switch { EntityState.Added => "Created", EntityState.Deleted => "Deleted", _ => "Updated" };
            var properties = entry.State == EntityState.Deleted ? [] : entry.Properties
                .Where(p => entry.State == EntityState.Added || p.IsModified)
                .Select(p => p.Metadata.GetColumnName()).Where(name => name is not null)
                .Cast<string>().Where(name => name is not "CreatedAt" and not "UpdatedAt")
                .Order(StringComparer.Ordinal).ToArray();
            var audit = AuditEntry.Create(AuditTenantId(entry.Entity),
                entry.Metadata.GetSchema() + "." + entry.Metadata.ClrType.Name.ToLowerInvariant(), entry.Entity.Id,
                operation, properties, currentActor);
            var outbox = OutboxEvent.Create(audit);
            Set<AuditEntry>().Add(audit);
            Set<OutboxEvent>().Add(outbox);
            generated.Add(audit);
            generated.Add(outbox);
        }
    }

    private void DetachGenerated()
    {
        foreach (var value in generated) Entry(value).State = EntityState.Detached;
        generated.Clear();
    }
}
