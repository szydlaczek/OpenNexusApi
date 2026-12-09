using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Domain;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Sales.Persistence;

public sealed class SalesDbContext(DbContextOptions<SalesDbContext> options, ITenantContext tenant, IAuditActor? actor = null)
    : TenantDbContext(options, tenant, actor)
{
    public DbSet<Pipeline> Pipelines => Set<Pipeline>();
    public DbSet<PipelineStage> Stages => Set<PipelineStage>();
    public DbSet<Opportunity> Opportunities => Set<Opportunity>();
    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.HasDefaultSchema("sales");
        var pipeline = Configure(model.Entity<Pipeline>(), "pipelines");
        pipeline.Property(e => e.Name).HasMaxLength(100).IsRequired();
        pipeline.Property(e => e.NormalizedName).HasMaxLength(100).IsRequired();
        pipeline.HasIndex(e => new { e.TenantId, e.NormalizedName }).IsUnique();
        pipeline.Navigation(e => e.Stages).HasField("_stages").UsePropertyAccessMode(PropertyAccessMode.Field);
        var stage = Configure(model.Entity<PipelineStage>(), "stages", false);
        stage.Property(e => e.Name).HasMaxLength(100).IsRequired();
        stage.HasAlternateKey(e => new { e.TenantId, e.PipelineId, e.Id });
        stage.HasOne<Pipeline>().WithMany(e => e.Stages).HasForeignKey(e => new { e.TenantId, e.PipelineId })
            .HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Cascade);
        stage.ToTable("stages", table => table.HasCheckConstraint("CK_stages_probability", "\"Probability\" BETWEEN 0 AND 100"));

        var opportunity = Configure(model.Entity<Opportunity>(), "opportunities");
        opportunity.Property(e => e.Title).HasMaxLength(200).IsRequired();
        opportunity.Property(e => e.Description).HasMaxLength(4000);
        opportunity.Property(e => e.Currency).HasMaxLength(3).IsRequired();
        opportunity.Property(e => e.Status).HasMaxLength(20).IsRequired();
        opportunity.Property(e => e.LostReason).HasMaxLength(1000);
        opportunity.Property(e => e.Amount).HasPrecision(18, 2);
        opportunity.Ignore(e => e.CustomFields);
        opportunity.Property<JsonDocument>("_customFields").HasColumnName("CustomFields").HasColumnType("jsonb").IsRequired();
        opportunity.HasIndex(e => new { e.TenantId, e.PipelineId, e.StageId, e.Status });
        opportunity.HasIndex(e => new { e.TenantId, e.CustomerId });
        opportunity.HasIndex(e => new { e.TenantId, e.ContactId, e.CustomerId });
        // Tenant/contact/customer FK is explicitly maintained in the OpportunityContacts migration.
        opportunity.HasIndex("_customFields").HasMethod("gin").HasDatabaseName("IX_opportunities_CustomFields_gin");
        opportunity.HasOne<PipelineStage>().WithMany().HasForeignKey(e => new { e.TenantId, e.PipelineId, e.StageId })
            .HasPrincipalKey(e => new { e.TenantId, e.PipelineId, e.Id }).OnDelete(DeleteBehavior.Restrict);
        opportunity.ToTable("opportunities", table =>
        {
            table.HasCheckConstraint("CK_opportunities_amount", "\"Amount\" BETWEEN 0 AND 1000000000000");
            table.HasCheckConstraint("CK_opportunities_probability", "\"Probability\" BETWEEN 0 AND 100");
            table.HasCheckConstraint("CK_opportunities_status", "\"Status\" IN ('Open','Won','Lost')");
            table.HasCheckConstraint("CK_opportunities_contact", "\"ContactId\" IS NULL OR (\"ContactId\" <> '00000000-0000-0000-0000-000000000000'::uuid AND \"CustomerId\" IS NOT NULL)");
        });

        ConfigureDocument(model.Entity<Quote>(), "quotes");
        ConfigureDocument(model.Entity<Order>(), "orders");
        model.Entity<Order>().HasIndex(e => new { e.TenantId, e.SourceQuoteId }).IsUnique();
        model.Entity<Order>().HasOne<Quote>().WithMany().HasForeignKey(e => new { e.TenantId, e.SourceQuoteId })
            .HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Restrict);

        // Technical allocator, accessed only by the parameterized tenant-scoped UPSERT.
        // It is not a business aggregate and intentionally does not generate audit events.
        var sequence = model.Entity<DocumentSequence>();
        sequence.ToTable("document_sequences", table =>
        {
            table.HasCheckConstraint("CK_sequence_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("CK_sequence_value", "\"LastValue\" > 0");
            table.HasCheckConstraint("CK_sequence_kind", "\"Kind\" IN ('Q','SO')");
        });
        sequence.HasKey(e => new { e.TenantId, e.Kind, e.Year });
        sequence.Property(e => e.Kind).HasMaxLength(2);
    }
    private EntityTypeBuilder<T> Configure<T>(EntityTypeBuilder<T> entity, string table, bool versioned = true) where T : TenantEntity
    {
        entity.ToTable(table, config => config.HasCheckConstraint("CK_" + table + "_tenant",
            "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid"));
        entity.HasKey(e => e.Id);
        entity.HasAlternateKey(e => new { e.TenantId, e.Id });
        entity.Property(e => e.TenantId).IsConcurrencyToken();
        entity.HasQueryFilter(e => e.TenantId == CurrentTenantId);
        if (versioned) entity.Property<long>("Version").IsConcurrencyToken();
        return entity;
    }
    private void ConfigureDocument<T>(EntityTypeBuilder<T> entity, string table) where T : TenantEntity
    {
        Configure(entity, table);
        entity.Property<string>("Number").HasMaxLength(40).IsRequired();
        entity.Property<string>("Title").HasMaxLength(200).IsRequired();
        entity.Property<string>("Currency").HasMaxLength(3).IsRequired();
        entity.Property<string>("Status").HasMaxLength(20).IsRequired();
        entity.Property<string>("StatusReason").HasMaxLength(1000);
        foreach (var total in new[] { "NetTotal", "TaxTotal", "GrossTotal" }) entity.Property<decimal>(total).HasPrecision(18, 2);
        entity.Ignore("Lines"); entity.Ignore("CustomFields");
        entity.Property<JsonDocument>("_customFields").HasColumnName("CustomFields").HasColumnType("jsonb").IsRequired();
        entity.Property<JsonDocument>("_lines").HasColumnName("Lines").HasColumnType("jsonb").IsRequired();
        entity.HasIndex("TenantId", "Number").IsUnique();
        entity.HasIndex("TenantId", "CustomerId");
        entity.HasIndex("TenantId", "OpportunityId");
        entity.HasIndex("_customFields").HasMethod("gin").HasDatabaseName("IX_" + table + "_CustomFields_gin");
        entity.HasOne<Opportunity>().WithMany().HasForeignKey("TenantId", "OpportunityId")
            .HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.ToTable(table, config =>
        {
            config.HasCheckConstraint("CK_" + table + "_totals", "\"NetTotal\" >= 0 AND \"TaxTotal\" >= 0 AND \"GrossTotal\" = \"NetTotal\" + \"TaxTotal\"");
            config.HasCheckConstraint("CK_" + table + "_lines", "jsonb_typeof(\"Lines\") = 'array' AND jsonb_array_length(\"Lines\") BETWEEN 1 AND 100");
            var statuses = table == "quotes" ? "'Draft','Sent','Accepted','Rejected','Expired','Converted'" : "'Draft','Confirmed','Completed','Cancelled'";
            config.HasCheckConstraint("CK_" + table + "_status", "\"Status\" IN (" + statuses + ")");
        });
    }
}
internal sealed class DocumentSequence
{
    public Guid TenantId { get; private set; }
    public string Kind { get; private set; } = "";
    public int Year { get; private set; }
    public long LastValue { get; private set; }
}
