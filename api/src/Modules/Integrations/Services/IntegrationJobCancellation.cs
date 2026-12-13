using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Platform.Core.MultiTenancy;

namespace OpenNexus.Modules.Integrations.Services;

public sealed class IntegrationJobCancellation(DbContextOptions<IntegrationsDbContext> options, ITenantContext tenant,
    TimeProvider clock)
{
    private sealed record Scope(Guid? TenantId) : ITenantContext;

    // Null hides missing and foreign jobs alike. Return the actual winning state on repeated or late requests.
    public async Task<JobState?> CancelAsync(Guid jobId, CancellationToken ct = default)
    {
        var tenantId = tenant.RequiredTenantId;
        await using var db = new IntegrationsDbContext(options, new Scope(tenantId));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var job = await db.Jobs.FromSqlInterpolated($"""
            SELECT * FROM integrations.jobs WHERE "TenantId" = {tenantId} AND "Id" = {jobId} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (job is null) return null;

        if (job.Cancel(clock.GetUtcNow())) await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (job.State == JobState.Cancelled) LocalJobSignal.Notify(tenantId, jobId);
        return job.State;
    }
}

// Process-local acceleration only. The locked database read before commit remains authoritative.
internal sealed class LocalJobSignal : IDisposable
{
    private static readonly Dictionary<(Guid, Guid), HashSet<LocalJobSignal>> Active = [];
    private readonly (Guid, Guid) key;
    private readonly CancellationTokenSource source = new();
    public CancellationToken Token => source.Token;

    public LocalJobSignal(Guid tenant, Guid job)
    {
        key = (tenant, job);
        lock (Active)
        {
            if (!Active.TryGetValue(key, out var signals)) Active[key] = signals = [];
            signals.Add(this);
        }
    }

    public static void Notify(Guid tenant, Guid job)
    {
        lock (Active)
        {
            if (Active.TryGetValue((tenant, job), out var signals))
                foreach (var signal in signals) _ = signal.NotifyAsync();
        }
    }

    private async Task NotifyAsync()
    {
        try { await source.CancelAsync(); }
        catch (AggregateException) { /* A callback cannot undo committed cancellation. */ }
    }

    public void Dispose()
    {
        lock (Active)
        {
            var signals = Active[key];
            signals.Remove(this);
            if (signals.Count == 0) Active.Remove(key);
            source.Dispose();
        }
    }
}
