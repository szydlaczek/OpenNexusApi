using OpenNexus.Platform.Core.Events;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Contacts.Domain;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Contacts.Persistence;

public sealed class ContactsDbContext(DbContextOptions<ContactsDbContext> options, ITenantContext tenant, IAuditActor? actor = null) : TenantDbContext(options, tenant, actor)
{
    public DbSet<Contact> Contacts => Set<Contact>();
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("contacts");
        var contact = modelBuilder.Entity<Contact>();
        contact.ToTable("contacts", table => table.HasCheckConstraint("CK_contacts_tenant_nonempty", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid"));
        contact.HasKey(entity => entity.Id);
        contact.HasAlternateKey(entity => new { entity.TenantId, entity.Id });
        contact.Property(entity => entity.TenantId).IsConcurrencyToken();
        contact.Property(entity => entity.Version).IsConcurrencyToken();
        contact.HasQueryFilter(entity => entity.TenantId == CurrentTenantId);
        contact.Property(entity => entity.FirstName).HasMaxLength(100).IsRequired();
        contact.Property(entity => entity.LastName).HasMaxLength(100).IsRequired();
        contact.Property(entity => entity.Email).HasMaxLength(320);
        contact.Property(entity => entity.Phone).HasMaxLength(50);
        contact.Property(entity => entity.JobTitle).HasMaxLength(100);
        contact.Ignore(entity => entity.CustomFields);
        contact.Property<JsonDocument>("_customFields").HasColumnName("CustomFields").HasColumnType("jsonb").IsRequired();
        contact.HasIndex(entity => new { entity.TenantId, entity.LastName, entity.FirstName });
        contact.HasIndex(entity => new { entity.TenantId, entity.CustomerId });
        // Principal for Sales's explicit tenant/contact/customer FK. CustomerId must remain nullable.
        contact.HasIndex(entity => new { entity.TenantId, entity.Id, entity.CustomerId }).IsUnique();
        contact.HasIndex("_customFields").HasDatabaseName("IX_contacts_CustomFields_gin").HasMethod("gin");
        // Cross-context composite FKs are explicitly owned by this module's initial migration.
    }
}
