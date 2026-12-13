using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Integrations.Services;

// The only implementation lives in the test suite. Effects must use this transaction and perform no external I/O.
public interface ILocalProbeEffect
{
    Task ApplyAsync(IntegrationsDbContext db, Guid tenantId, ProbeJob payload, CancellationToken ct);
}

public sealed class ProbeEffectException(bool transient) : Exception("Local probe failed.")
{
    public bool Transient { get; } = transient;
}

public enum AttemptOutcome { Succeeded, RetryScheduled, Failed, LeaseLost, Cancelled }

public sealed class ProbeJobCompletion(DbContextOptions<IntegrationsDbContext> options, ITenantContext tenant,
    TimeProvider clock, ILocalProbeEffect effect, IMembershipAccessReader? access = null)
{
    private sealed record Scope(Guid? TenantId) : ITenantContext;
    private static readonly TimeSpan AttemptLimit = TimeSpan.FromSeconds(15);

    public async Task<bool> TryCompleteAsync(Guid jobId, Guid token, CancellationToken ct = default) =>
        await RunAttemptAsync(jobId, token, ct) == AttemptOutcome.Succeeded;

    public async Task<AttemptOutcome> RunAttemptAsync(Guid jobId, Guid token, CancellationToken stopping = default)
    {
        var tenantId = tenant.RequiredTenantId;
        stopping.ThrowIfCancellationRequested();
        var deadline = clock.GetUtcNow() + AttemptLimit;
        using var timer = new CancellationTokenSource(AttemptLimit, clock);
        using var signal = new LocalJobSignal(tenantId, jobId);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping, timer.Token, signal.Token);
        JobFailure failure;
        try
        {
            return await ExecuteAsync(tenantId, jobId, token, deadline, linked.Token);
        }
        catch (Exception) when (signal.Token.IsCancellationRequested)
        {
            return AttemptOutcome.Cancelled;
        }
        catch (Exception) when (timer.IsCancellationRequested || clock.GetUtcNow() >= deadline)
        {
            failure = JobFailure.Timeout;
        }
        catch (ProbeEffectException ex)
        {
            failure = ex.Transient ? JobFailure.Transient : JobFailure.Permanent;
        }

        // The failed effect transaction is gone. Recheck ownership under a fresh lock using only host cancellation.
        stopping.ThrowIfCancellationRequested();
        await using var db = new IntegrationsDbContext(options, new Scope(tenantId));
        await using var tx = await db.Database.BeginTransactionAsync(stopping);
        var job = await LockAsync(db, tenantId, jobId, stopping);
        var now = clock.GetUtcNow();
        if (job?.State == JobState.Cancelled) return AttemptOutcome.Cancelled;
        if (job is null || !job.HoldsLease(token, now)) return AttemptOutcome.LeaseLost;
        var until = job.LeaseUntil!.Value;
        job.Fail(token, now, failure);
        await db.SaveChangesAsync(stopping);
        stopping.ThrowIfCancellationRequested();
        if (clock.GetUtcNow() >= until) return AttemptOutcome.LeaseLost;
        await tx.CommitAsync(stopping);
        return job.State == JobState.Failed ? AttemptOutcome.Failed : AttemptOutcome.RetryScheduled;
    }

    private async Task<AttemptOutcome> ExecuteAsync(Guid tenantId, Guid jobId, Guid token,
        DateTimeOffset deadline, CancellationToken ct)
    {
        await using var db = new IntegrationsDbContext(options, new Scope(tenantId));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Only competing executions of the same lease take this lock. Cancellation never waits on it.
        var resource = $"integrations:probe:{tenantId:D}:{jobId:D}:{token:D}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({resource}, 0))", ct);
        var candidate = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(j =>
            j.TenantId == tenantId && j.Id == jobId && (j.Kind == IntegrationJob.ProbeKind || j.Kind == IntegrationJob.UserProbeKind) &&
            j.KindVersion == IntegrationJob.ProbeVersion, ct);
        if (candidate?.State == JobState.Cancelled) return AttemptOutcome.Cancelled;
        if (candidate is null || !candidate.HoldsLease(token, clock.GetUtcNow())) return AttemptOutcome.LeaseLost;
        await AuthorizeAsync(candidate, ct);
        CheckDeadline();
        if (!candidate.HoldsLease(token, clock.GetUtcNow())) return AttemptOutcome.LeaseLost;
        await effect.ApplyAsync(db, tenantId, new ProbeJob(candidate.Reference), ct);
        CheckDeadline();

        // READ COMMITTED sees cancellation or lease replacement during the effect. No tracked snapshot is reused.
        var job = await LockAsync(db, tenantId, jobId, ct);
        var now = clock.GetUtcNow();
        if (job?.State == JobState.Cancelled) return AttemptOutcome.Cancelled;
        if (job is null || !job.HoldsLease(token, now)) return AttemptOutcome.LeaseLost;
        CheckDeadline();
        if (candidate.Kind != job.Kind || candidate.ActorIssuer != job.ActorIssuer ||
            candidate.ActorSubject != job.ActorSubject || candidate.Reference != job.Reference)
            throw new ProbeEffectException(false);
        var until = job.LeaseUntil!.Value;
        db.JobReceipts.Add(job.Complete(token, now));
        await db.SaveChangesAsync(ct);
        // Re-read after local writes, while rollback can still discard the effect, receipt and audit.
        await AuthorizeAsync(job, ct);
        CheckDeadline();
        if (clock.GetUtcNow() >= until) return AttemptOutcome.LeaseLost;
        await tx.CommitAsync(ct);
        return AttemptOutcome.Succeeded;

        // A cooperative handler can return late even after receiving cancellation.
        void CheckDeadline()
        {
            ct.ThrowIfCancellationRequested();
            if (clock.GetUtcNow() >= deadline) throw new TimeoutException();
        }
    }

    private async Task AuthorizeAsync(IntegrationJob job, CancellationToken ct)
    {
        if (job.Kind == IntegrationJob.ProbeKind && job.ActorIssuer is null && job.ActorSubject is null) return;
        if (job.Kind != IntegrationJob.UserProbeKind ||
            !await UserProbeAccess.AllowedAsync(access, job.TenantId, job.ActorIssuer, job.ActorSubject, ct))
            throw new ProbeEffectException(false);
    }

    private static Task<IntegrationJob?> LockAsync(IntegrationsDbContext db, Guid tenantId, Guid jobId,
        CancellationToken ct) =>
        db.Jobs.FromSqlInterpolated($"""
            SELECT * FROM integrations.jobs
            WHERE "TenantId" = {tenantId} AND "Id" = {jobId}
              AND "Kind" IN ({IntegrationJob.ProbeKind}, {IntegrationJob.UserProbeKind}) AND "KindVersion" = {IntegrationJob.ProbeVersion}
            FOR UPDATE
            """).SingleOrDefaultAsync(ct);
}
