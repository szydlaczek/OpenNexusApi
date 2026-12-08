using OpenNexus.Platform.Core.Events;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Metadata.Domain;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Metadata.Persistence;

public sealed class MetadataDbContext(DbContextOptions<MetadataDbContext> options, ITenantContext tenant, IAuditActor? actor = null) : TenantDbContext(options, tenant, actor)
{
    public DbSet<CustomFieldDefinition> Fields => Set<CustomFieldDefinition>();
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("metadata");
        var field = modelBuilder.Entity<CustomFieldDefinition>();
        field.ToTable("custom_field_definitions", table => table.HasCheckConstraint("CK_fields_tenant_nonempty", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid"));
        field.HasKey(entity => entity.Id);
        field.HasAlternateKey(entity => new { entity.TenantId, entity.Id });
        field.HasQueryFilter(entity => entity.TenantId == CurrentTenantId);
        field.Property(entity => entity.TenantId).IsConcurrencyToken();
        field.Property(entity => entity.Version).IsConcurrencyToken();
        field.Property(entity => entity.EntityType).HasMaxLength(100).IsRequired();
        field.Property(entity => entity.Key).HasMaxLength(64).IsRequired();
        field.Property(entity => entity.Type).HasConversion<string>().HasMaxLength(20).IsRequired();
        field.Property(entity => entity.Label).HasMaxLength(200).IsRequired();
        field.Property(entity => entity.Description).HasMaxLength(1000);
        field.Property(entity => entity.ReadPermission).HasMaxLength(200);
        field.Property(entity => entity.WritePermission).HasMaxLength(200);
        field.Ignore(entity => entity.Options);
        field.Property<string[]>("_options").HasColumnName("Options").HasColumnType("text[]").IsRequired();
        field.HasIndex(entity => new { entity.TenantId, entity.EntityType, entity.Key }).IsUnique();
    }
}
