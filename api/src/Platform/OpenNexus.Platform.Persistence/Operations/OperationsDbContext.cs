using Microsoft.EntityFrameworkCore;

namespace OpenNexus.Platform.Persistence.Operations;

// Trusted infrastructure store. API handlers MUST explicitly constrain every query by
// signed tenant or exact external identity; background workers have no HTTP tenant.
public sealed class OperationsDbContext(DbContextOptions<OperationsDbContext> options) : DbContext(options)
{
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<OutboxEvent> Outbox => Set<OutboxEvent>();
    public DbSet<EventReceipt> Receipts => Set<EventReceipt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => Map(modelBuilder, false);

    internal static void Map(ModelBuilder modelBuilder, bool excludeFromMigrations)
    {
        var audit = modelBuilder.Entity<AuditEntry>();
        audit.ToTable("entries", "audit", table => table.ExcludeFromMigrations(excludeFromMigrations));
        audit.HasKey(e => e.Id);
        audit.Property(e => e.EntityType).HasMaxLength(150).IsRequired();
        audit.Property(e => e.Operation).HasMaxLength(20).IsRequired();
        audit.Property(e => e.ActorIssuer).HasMaxLength(512);
        audit.Property(e => e.ActorSubject).HasMaxLength(256);
        audit.Property(e => e.CorrelationId).HasMaxLength(64).IsRequired();
        audit.Property(e => e.ChangedProperties).HasColumnType("text[]").IsRequired();
        audit.HasIndex(e => new { e.TenantId, e.OccurredAt, e.Id });
        audit.HasIndex(e => new { e.TenantId, e.EntityType, e.EntityId, e.OccurredAt });
        audit.HasIndex(e => new { e.ActorIssuer, e.ActorSubject, e.OccurredAt }).HasFilter("\"TenantId\" IS NULL");

        var outbox = modelBuilder.Entity<OutboxEvent>();
        outbox.ToTable("outbox", "messaging", table => table.ExcludeFromMigrations(excludeFromMigrations));
        outbox.HasKey(e => e.EventId);
        outbox.Property(e => e.State).HasMaxLength(20).IsRequired();
        outbox.Property(e => e.LastError).HasMaxLength(100);
        outbox.HasIndex(e => new { e.State, e.AvailableAt, e.EventId });
        outbox.HasOne<AuditEntry>().WithOne().HasForeignKey<OutboxEvent>(e => e.EventId).OnDelete(DeleteBehavior.Restrict);

        var receipt = modelBuilder.Entity<EventReceipt>();
        receipt.ToTable("receipts", "messaging", table => table.ExcludeFromMigrations(excludeFromMigrations));
        receipt.HasKey(e => e.EventId);
        receipt.HasOne<OutboxEvent>().WithOne().HasForeignKey<EventReceipt>(e => e.EventId).OnDelete(DeleteBehavior.Restrict);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ProtectEvidence();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ProtectEvidence();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }
    private void ProtectEvidence()
    {
        if (ChangeTracker.Entries<AuditEntry>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Audit entries are append-only.");
    }
}
