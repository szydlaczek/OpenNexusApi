using Microsoft.EntityFrameworkCore;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.__MODULE__.Persistence;

public sealed class __MODULE__DbContext(
    DbContextOptions<__MODULE__DbContext> options, ITenantContext tenantContext, IAuditActor? actor = null)
    : TenantDbContext(options, tenantContext, actor)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("__MODULEID__");
#if (ValidEntity && ValidTable)
        var entity = modelBuilder.Entity<global::OpenNexus.Modules.__MODULE__.Domain.__ENTITY__>();
        entity.ToTable("__TABLE__", table => table.HasCheckConstraint(
            "CK___TABLE___tenant_nonempty", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid"));
        entity.HasKey(row => row.Id);
        entity.HasAlternateKey(row => new { row.TenantId, row.Id });
        entity.Property(row => row.TenantId).IsConcurrencyToken();
        entity.Property(row => row.Version).IsConcurrencyToken();
        entity.HasQueryFilter(row => row.TenantId == CurrentTenantId);
#else
        // Add explicit tenant filters, keys and concurrency checks for each tenant entity.
#endif
    }
}
