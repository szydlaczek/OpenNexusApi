using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Platform.Core.MultiTenancy;

namespace OpenNexus.Modules.Integrations.Services;

// The only implementation lives in the test suite. Effects must use this transaction and perform no external I/O.
public interface ILocalProbeEffect
{
    Task ApplyAsync(IntegrationsDbContext db, Guid tenantId, ProbeJob payload, CancellationToken ct);
}

public sealed class ProbeJobCompletion(DbContextOptions<IntegrationsDbContext> options, ITenantContext tenant,
    TimeProvider clock, ILocalProbeEffect effect)
{
    private sealed record Scope(Guid? TenantId) : ITenantContext;

    public async Task<bool> TryCompleteAsync(Guid jobId, Guid token, CancellationToken ct = default)
    {
        var tenantId = tenant.RequiredTenantId;
        await using var db = new IntegrationsDbContext(options, new Scope(tenantId));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var job = await db.Jobs.FromSqlInterpolated($"""
            SELECT * FROM integrations.jobs
            WHERE "TenantId" = {tenantId} AND "Id" = {jobId}
              AND "Kind" = {IntegrationJob.ProbeKind} AND "KindVersion" = {IntegrationJob.ProbeVersion}
            FOR UPDATE
            """).SingleOrDefaultAsync(ct);

        // Waiting for another transaction can consume the lease. Trust only the locked row.
        var now = clock.GetUtcNow();
        if (job is null || !job.HoldsLease(token, now)) return false;
        var until = job.LeaseUntil!.Value;
        db.JobReceipts.Add(job.Complete(token, now));
        await effect.ApplyAsync(db, tenantId, new ProbeJob(job.Reference), ct);
        await db.SaveChangesAsync(ct);

        // Disposing an uncommitted transaction also rolls back the effect, audit and source Outbox.
        if (clock.GetUtcNow() >= until) return false;
        await tx.CommitAsync(ct);
        return true;
    }
}
