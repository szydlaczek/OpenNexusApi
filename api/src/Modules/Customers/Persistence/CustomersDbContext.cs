using OpenNexus.Platform.Core.Events;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Domain;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Customers.Persistence;

public sealed class CustomersDbContext(
    DbContextOptions<CustomersDbContext> options, ITenantContext tenantContext, IAuditActor? actor = null)
    : TenantDbContext(options, tenantContext, actor)
{
    public DbSet<Customer> Customers => Set<Customer>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("customers");
        var customer = modelBuilder.Entity<Customer>();
        customer.ToTable("customers", table => table.HasCheckConstraint(
            "CK_customers_tenant_nonempty", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid"));
        customer.HasKey(entity => entity.Id);
        customer.HasAlternateKey(entity => new { entity.TenantId, entity.Id });
        // Ensures even detached UPDATE/DELETE statements include the original tenant in WHERE.
        customer.Property(entity => entity.TenantId).IsConcurrencyToken();
        customer.Property(entity => entity.Version).IsRequired().HasDefaultValue(1L).IsConcurrencyToken();
        customer.ToTable("customers", table => table.HasCheckConstraint("CK_customers_version", "\"Version\" > 0"));
        customer.HasQueryFilter(entity => entity.TenantId == CurrentTenantId);
        customer.Property(entity => entity.Name).HasMaxLength(200).IsRequired();
        customer.Property(entity => entity.Email).HasMaxLength(320);
        customer.Property(entity => entity.Phone).HasMaxLength(50);
        customer.Property(entity => entity.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        customer.Ignore(entity => entity.CustomFields);
        customer.Property<System.Text.Json.JsonDocument>("_customFields").HasColumnName("CustomFields").HasColumnType("jsonb").IsRequired();
        customer.HasIndex(entity => new { entity.TenantId, entity.Name });
        customer.HasIndex("_customFields").HasDatabaseName("IX_customers_CustomFields_gin").HasMethod("gin");
    }
}
