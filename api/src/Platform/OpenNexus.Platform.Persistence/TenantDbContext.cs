using Microsoft.EntityFrameworkCore;
using OpenNexus.Platform.Core.MultiTenancy;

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
        var changes = ChangeTracker.Entries<TenantEntity>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToArray();
        // Global directory roots may be saved without an active tenant; tenant entities never may.
        if (changes.Length == 0) return;
        var tenantId = CurrentTenantId;
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in changes)
        {
            if (entry.State == EntityState.Added && entry.Entity.TenantId == Guid.Empty)
            {
                entry.Entity.TenantId = tenantId;
            }

            if (entry.Entity.TenantId != tenantId ||
                (entry.State != EntityState.Added && entry.Property(entity => entity.TenantId).OriginalValue != tenantId))
            {
                throw new InvalidOperationException("Cross-tenant writes are forbidden.");
            }

            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAt = now;
            }
            else
            {
                entry.Property(entity => entity.CreatedAt).IsModified = false;
            }

            entry.Entity.UpdatedAt = now;
        }
    }
}
