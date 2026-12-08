using OpenNexus.Platform.Core.Events;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Activities.Domain;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Activities.Persistence;

public sealed class ActivitiesDbContext(DbContextOptions<ActivitiesDbContext> options, ITenantContext tenant, IAuditActor? actor = null) : TenantDbContext(options, tenant, actor)
{
    public DbSet<Activity> Activities => Set<Activity>();
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("activities");
        var activity = modelBuilder.Entity<Activity>();
        activity.ToTable("activities", table =>
        {
            table.HasCheckConstraint("CK_activities_tenant_nonempty", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("CK_activities_single_target", "\"CustomerId\" IS NULL OR \"ContactId\" IS NULL");
            table.HasCheckConstraint("CK_activities_time_range", "\"EndsAt\" IS NULL OR (\"StartsAt\" IS NOT NULL AND \"EndsAt\" >= \"StartsAt\")");
        });
        activity.HasKey(entity => entity.Id);
        activity.HasAlternateKey(entity => new { entity.TenantId, entity.Id });
        activity.Property(entity => entity.TenantId).IsConcurrencyToken();
        activity.Property(entity => entity.Version).IsConcurrencyToken();
        activity.HasQueryFilter(entity => entity.TenantId == CurrentTenantId);
        activity.Property(entity => entity.Subject).HasMaxLength(200).IsRequired();
        activity.Property(entity => entity.Description).HasMaxLength(4000);
        activity.Property(entity => entity.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        activity.Property(entity => entity.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        activity.Ignore(entity => entity.CustomFields);
        activity.Property<JsonDocument>("_customFields").HasColumnName("CustomFields").HasColumnType("jsonb").IsRequired();
        activity.HasIndex(entity => new { entity.TenantId, entity.Status, entity.DueAt });
        activity.HasIndex(entity => new { entity.TenantId, entity.CustomerId });
        activity.HasIndex(entity => new { entity.TenantId, entity.ContactId });
        activity.HasIndex("_customFields").HasDatabaseName("IX_activities_CustomFields_gin").HasMethod("gin");
        // Cross-context composite FKs are explicitly owned by this module's initial migration.
    }
}
