using Microsoft.EntityFrameworkCore;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Domain;

namespace OpenNexus.Platform.Persistence;

public abstract class TenantDbContext(DbContextOptions options, ITenantContext tenantContext) : DbContext(options)
{
    protected Guid CurrentTenantId => tenantContext.RequiredTenantId;

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceTenantIsolation();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceTenantIsolation();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnforceTenantIsolation()
    {
        var changes = ChangeTracker.Entries<Entity>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToArray();
        var now = DateTimeOffset.UtcNow;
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
        }
    }
}
