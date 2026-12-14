using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Platform.Core.MultiTenancy;

namespace OpenNexus.Modules.Integrations.Services;

internal sealed class IntegrationJobLeaseRenewal(DbContextOptions<IntegrationsDbContext> options,
    ITenantContext tenant, TimeProvider clock)
{
    private sealed record Scope(Guid? TenantId) : ITenantContext;
    private readonly Scope scope = new(tenant.RequiredTenantId);

    internal async Task<DateTimeOffset?> TryRenewAsync(Guid jobId, Guid token, CancellationToken ct = default)
    {
        if (jobId == Guid.Empty || token == Guid.Empty) return null;
        await using var db = new IntegrationsDbContext(options, scope);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var job = await db.Jobs.FromSqlInterpolated($"""
            SELECT * FROM integrations.jobs
            WHERE "TenantId" = {scope.TenantId} AND "Id" = {jobId}
              AND "Kind" IN ({IntegrationJob.ProbeKind}, {IntegrationJob.UserProbeKind})
              AND "KindVersion" = {IntegrationJob.ProbeVersion}
              AND "State" = 'Running' AND "LeaseToken" = {token}
            FOR UPDATE
            """).SingleOrDefaultAsync(ct);

        if (job?.LeaseUntil is not { } original || !job.TryRenewLease(token, clock.GetUtcNow())) return null;
        await db.SaveChangesAsync(ct);
        // Even the original lease must still be live at the final pre-commit check.
        if (clock.GetUtcNow() >= original) return null;
        await tx.CommitAsync(ct);
        return job.LeaseUntil;
    }
}
