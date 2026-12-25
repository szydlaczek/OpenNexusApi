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
        // Add explicit tenant filters, keys and concurrency checks for each tenant entity.
    }
}
