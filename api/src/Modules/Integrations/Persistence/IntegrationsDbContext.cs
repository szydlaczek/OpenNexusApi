using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;
using OpenNexus.Platform.Domain;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Integrations.Persistence;

public sealed class IntegrationsDbContext(DbContextOptions<IntegrationsDbContext> options, ITenantContext tenant, IAuditActor? actor = null,
    ICurrentUser? currentUser = null)
    : TenantDbContext(options, tenant, actor)
{
    private readonly ITenantContext jobScope = tenant;
    private readonly IAuditActor? jobActor = actor;
    internal bool HasRequestActor => currentUser?.Principal.Identities.Any(i => i.IsAuthenticated) == true ||
        jobActor?.Current is { Issuer: not null } or { Subject: not null };
    internal Guid JobTenantId => CurrentTenantId;
    // Operational metadata only. No job, actor, business audit or source event belongs here.
    private sealed class JobCheckpoint
    {
        public bool Singleton { get; set; } = true;
        public Guid AfterTenant { get; set; }
        public long Revision { get; set; }
    }

    private void RequireRoutingContext()
    {
        if (jobScope.TenantId is not null || currentUser is not null || jobActor is not null)
            throw new InvalidOperationException("Job routing requires a dedicated background context.");
    }

    internal async Task<(Guid AfterTenant, long Revision)> ReadCheckpointAsync(CancellationToken ct)
    {
        RequireRoutingContext();
        var row = await Set<JobCheckpoint>().AsNoTracking().SingleAsync(ct);
        return (row.AfterTenant, row.Revision);
    }

    internal async Task<bool> TryAdvanceCheckpointAsync(long revision, Guid afterTenant, CancellationToken ct)
    {
        RequireRoutingContext();
        return await Set<JobCheckpoint>().Where(c => c.Revision == revision)
            .ExecuteUpdateAsync(update => update
                .SetProperty(c => c.AfterTenant, afterTenant)
                .SetProperty(c => c.Revision, c => c.Revision + 1), ct) == 1;
    }

    // Infrastructure only. Keep this scalar projection aligned with IntegrationJobClaimer.
    internal async Task<Guid[]> ReadDueJobTenantsAsync(TimeProvider clock, Guid after, int limit,
        CancellationToken ct = default)
    {
        RequireRoutingContext();
        if (limit is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(limit));

        var now = clock.GetUtcNow();
        return await Database.SqlQuery<Guid>($"""
            SELECT DISTINCT "TenantId" FROM integrations.jobs
            WHERE "TenantId" > {after} AND "Kind" IN ({IntegrationJob.ProbeKind}, {IntegrationJob.UserProbeKind})
              AND "KindVersion" = {IntegrationJob.ProbeVersion} AND "AvailableAt" <= {now}
              AND ("State" = 'Pending' OR ("State" = 'Running' AND "LeaseUntil" <= {now}))
            ORDER BY "TenantId" LIMIT {limit}
            """).ToArrayAsync(ct);
    }

    public DbSet<IntegrationJob> Jobs => Set<IntegrationJob>();
    public DbSet<JobReceipt> JobReceipts => Set<JobReceipt>();
    public DbSet<WebhookSubscription> Subscriptions => Set<WebhookSubscription>();
    public DbSet<WebhookDelivery> Deliveries => Set<WebhookDelivery>();
    public DbSet<WebhookAttempt> Attempts => Set<WebhookAttempt>();
    public DbSet<WebhookReceipt> Receipts => Set<WebhookReceipt>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.HasDefaultSchema("integrations");
        var checkpoint = model.Entity<JobCheckpoint>();
        checkpoint.ToTable("job_checkpoint", t => t.HasCheckConstraint("CK_job_checkpoint_singleton", "\"Singleton\""));
        checkpoint.HasKey(c => c.Singleton);
        checkpoint.HasData(new JobCheckpoint());

        var job = Tenant(model.Entity<IntegrationJob>(), "jobs");
        job.Property(e => e.Kind).HasMaxLength(64).IsConcurrencyToken();
        job.Property(e => e.ActorIssuer).HasMaxLength(512).IsConcurrencyToken();
        job.Property(e => e.ActorSubject).HasMaxLength(256).IsConcurrencyToken();
        job.ToTable("jobs", t => t.HasCheckConstraint("CK_jobs_actor", """
            ("Kind" = 'probe' AND "ActorIssuer" IS NULL AND "ActorSubject" IS NULL)
            OR ("Kind" = 'user-probe' AND "ActorIssuer" IS NOT NULL AND btrim("ActorIssuer") <> ''
                AND "ActorSubject" IS NOT NULL AND btrim("ActorSubject") <> '')
            """));
        job.Property(e => e.IdempotencyKey).HasMaxLength(IntegrationJob.KeyLimit);
        job.Property(e => e.State).HasConversion<string>().HasMaxLength(16).IsConcurrencyToken();
        job.Property(e => e.Failure).HasConversion<string>().HasMaxLength(16);
        job.Property(e => e.LeaseToken).IsConcurrencyToken();
        job.Property(e => e.LeaseUntil).IsConcurrencyToken();
        job.HasIndex(e => new { e.TenantId, e.Kind, e.IdempotencyKey }).IsUnique();
        job.HasIndex(e => new { e.TenantId, e.State, e.AvailableAt, e.Id });
        job.HasIndex(e => new { e.TenantId, e.State, e.LeaseUntil, e.Id });
        job.ToTable("jobs", t => t.HasCheckConstraint("CK_jobs_lease", """
            ("State" = 'Cancelled' AND "Attempts" >= 0 AND "CancellationRequestedAt" IS NOT NULL
                AND "Failure" IS NULL AND "LeaseToken" IS NULL AND "LeaseUntil" IS NULL)
            OR ("CancellationRequestedAt" IS NULL AND (
            ("State" = 'Pending' AND "LeaseToken" IS NULL AND "LeaseUntil" IS NULL AND
                (("Attempts" = 0 AND "Failure" IS NULL) OR
                 ("Attempts" BETWEEN 1 AND 2 AND "Failure" IS NOT NULL AND "Failure" IN ('Transient','Timeout','LeaseExpired'))))
            OR ("State" = 'Running' AND "Attempts" > 0 AND "Failure" IS NULL AND "LeaseToken" IS NOT NULL AND "LeaseUntil" IS NOT NULL)
            OR ("State" = 'Succeeded' AND "Attempts" > 0 AND "Failure" IS NULL AND "LeaseToken" IS NULL AND "LeaseUntil" IS NULL)
            OR ("State" = 'Failed' AND "Attempts" > 0 AND "LeaseToken" IS NULL AND "LeaseUntil" IS NULL
                AND "Failure" IS NOT NULL AND "Failure" IN ('Transient','Timeout','Permanent','LeaseExpired'))
            ))
            """));

        var jobReceipt = Tenant(model.Entity<JobReceipt>(), "job_receipts");
        jobReceipt.HasOne<IntegrationJob>().WithOne().HasForeignKey<JobReceipt>(r => new { r.TenantId, r.JobId })
            .HasPrincipalKey<IntegrationJob>(j => new { j.TenantId, j.Id }).OnDelete(DeleteBehavior.Restrict);

        var sub = Tenant(model.Entity<WebhookSubscription>(), "subscriptions");
        sub.Property(e => e.Version).IsConcurrencyToken();
        sub.Property(e => e.Name).HasMaxLength(200);
        sub.Property(e => e.Url).HasMaxLength(2048);
        sub.Property(e => e.ProtectedSecret).HasMaxLength(8192);
        sub.Property(e => e.SponsorIssuer).HasMaxLength(512);
        sub.Property(e => e.SponsorSubject).HasMaxLength(256);
        sub.Ignore(e => e.EntityTypes);
        sub.Property<string[]>("_entityTypes").HasColumnName("EntityTypes").HasColumnType("text[]").IsRequired();
        sub.HasIndex(e => new { e.TenantId, e.CreatedAt, e.Id });
        sub.ToTable("subscriptions", t => t.HasCheckConstraint("CK_subscriptions_versions", "\"Version\" > 0 AND \"SecretVersion\" > 0"));

        var delivery = Tenant(model.Entity<WebhookDelivery>(), "deliveries");
        delivery.Property(e => e.Version).IsConcurrencyToken();
        delivery.Property(e => e.EntityType).HasMaxLength(150);
        delivery.Property(e => e.Payload).HasMaxLength(4096);
        delivery.Property(e => e.State).HasMaxLength(20);
        delivery.Property(e => e.LastError).HasMaxLength(50);
        delivery.HasIndex(e => new { e.TenantId, e.SubscriptionId, e.EventId }).IsUnique();
        delivery.HasIndex(e => new { e.State, e.AvailableAt, e.Id });
        delivery.HasOne<WebhookSubscription>().WithMany().HasForeignKey(e => new { e.TenantId, e.SubscriptionId })
            .HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Restrict);
        delivery.ToTable("deliveries", t =>
        {
            t.HasCheckConstraint("CK_deliveries_state", "\"State\" IN ('Pending','Succeeded','Failed','Suspended')");
            t.HasCheckConstraint("CK_deliveries_counts", "\"Version\" > 0 AND \"Attempts\" >= 0 AND \"CycleAttempts\" BETWEEN 0 AND 5 AND \"Attempts\" >= \"CycleAttempts\"");
        });
        var attempt = Tenant(model.Entity<WebhookAttempt>(), "attempts");
        attempt.Property(e => e.Error).HasMaxLength(50);
        attempt.HasIndex(e => new { e.TenantId, e.DeliveryId, e.Number }).IsUnique();
        attempt.HasOne<WebhookDelivery>().WithMany().HasForeignKey(e => new { e.TenantId, e.DeliveryId })
            .HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Restrict);
        attempt.ToTable("attempts", t => t.HasCheckConstraint("CK_attempts_number", "\"Number\" > 0"));
        var receipt = model.Entity<WebhookReceipt>();
        receipt.ToTable("receipts");
        receipt.HasKey(e => e.EventId); // This table is the webhooks-v1 subscriber's unique receipt namespace.
        receipt.HasQueryFilter(e => e.TenantId == CurrentTenantId);
    }
    private EntityTypeBuilder<T> Tenant<T>(EntityTypeBuilder<T> entity, string table) where T : TenantEntity
    {
        entity.ToTable(table, t => t.HasCheckConstraint("CK_" + table + "_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid"));
        entity.HasKey(e => e.Id);
        entity.HasAlternateKey(e => new { e.TenantId, e.Id });
        entity.Property(e => e.TenantId).IsConcurrencyToken();
        entity.HasQueryFilter(e => e.TenantId == CurrentTenantId);
        return entity;
    }
}
// Operational idempotency row; no business audit/source event is generated for receipt insertion.
public sealed class WebhookReceipt
{
    public Guid EventId { get; private set; }
    public Guid TenantId { get; private set; }
    public DateTimeOffset ReceivedAt { get; private set; }
    private WebhookReceipt() { }
    public WebhookReceipt(Guid eventId, Guid tenantId, DateTimeOffset now) => (EventId, TenantId, ReceivedAt) = (eventId, tenantId, now);
}
public sealed record WebhookTenantScope(Guid? TenantId) : ITenantContext;
