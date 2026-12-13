using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Integrations.Services;

// Trusted module code only. The caller owns any existing Integrations transaction.
public sealed class IntegrationJobQueue(IntegrationsDbContext db)
{
    public async Task<Guid> EnqueueAsync(ProbeJob payload, string key, DateTimeOffset availableAt, CancellationToken ct = default)
    {
        if (db.HasRequestActor) throw new RequestAccessDeniedException();
        return await PersistAsync(db, IntegrationJob.Schedule(db.JobTenantId, payload, key, availableAt), ct);
    }

    internal static Task<Guid> PersistUserProbeAsync(IntegrationsDbContext db, IntegrationJob job, CancellationToken ct)
    {
        if (job.TenantId != db.JobTenantId || job.Kind != IntegrationJob.UserProbeKind)
            throw new RequestAccessDeniedException();
        return PersistAsync(db, job, ct);
    }

    private static async Task<Guid> PersistAsync(IntegrationsDbContext db, IntegrationJob job, CancellationToken ct)
    {
        await using var owned = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;

        // Serialize even the first insert. A separate READ COMMITTED query sees the winner after waiting.
        var resource = $"integrations:jobs:{job.TenantId:D}:{job.Kind}:{job.IdempotencyKey}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({resource}, 0))", ct);
        var existing = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(j =>
            j.TenantId == job.TenantId && j.Kind == job.Kind && j.IdempotencyKey == job.IdempotencyKey, ct);
        if (existing is null)
        {
            db.Jobs.Add(job);
            await db.SaveChangesAsync(ct);
        }
        else if (existing.KindVersion != job.KindVersion || existing.Reference != job.Reference ||
                 existing.ActorIssuer != job.ActorIssuer || existing.ActorSubject != job.ActorSubject)
            throw new DomainException("job_key_conflict", "The job key already identifies a different payload.");

        if (owned is not null) await owned.CommitAsync(ct);
        return existing?.Id ?? job.Id;
    }
}

public sealed record JobLease(Guid JobId, ProbeJob Payload, int Attempt, Guid Token, DateTimeOffset Until);

public sealed class IntegrationJobClaimer(DbContextOptions<IntegrationsDbContext> options, ITenantContext tenant, TimeProvider clock)
{
    private sealed record Scope(Guid? TenantId) : ITenantContext;

    public async Task<JobLease?> ClaimAsync(CancellationToken ct = default)
    {
        var tenantId = tenant.RequiredTenantId;
        await using var db = new IntegrationsDbContext(options, new Scope(tenantId));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        var job = await db.Jobs.FromSqlInterpolated($"""
            SELECT * FROM integrations.jobs
            WHERE "TenantId" = {tenantId} AND "Kind" IN ({IntegrationJob.ProbeKind}, {IntegrationJob.UserProbeKind})
              AND "KindVersion" = {IntegrationJob.ProbeVersion} AND "AvailableAt" <= {now}
              AND ("State" = 'Pending' OR ("State" = 'Running' AND "LeaseUntil" <= {now}))
            ORDER BY "AvailableAt", "Id" LIMIT 1 FOR UPDATE SKIP LOCKED
            """).SingleOrDefaultAsync(ct);
        if (job is null) return null;

        var exhausted = job.CloseExhaustedLease(now);
        if (!exhausted) job.Claim(now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (exhausted) return null;
        return new(job.Id, new(job.Reference), job.Attempts, job.LeaseToken!.Value, job.LeaseUntil!.Value);
    }
}
