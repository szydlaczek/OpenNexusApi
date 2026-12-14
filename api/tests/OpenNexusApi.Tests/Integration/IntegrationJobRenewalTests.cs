using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class IntegrationJobTests
{
    private IntegrationJobLeaseRenewal Renewal(Guid? tenant, TimeProvider clock, params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<IntegrationsDbContext>().UseNpgsql(fixture.ConnectionString)
            .AddInterceptors(interceptors).Options, new Scope(tenant), clock);

    [Fact]
    public async Task Concurrent_renewal_moves_one_deadline_and_fences_stale_recovery_without_changing_ownership()
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        await using var stale = fixture.IntegrationsContext(tenant);
        var original = await stale.Jobs.SingleAsync();
        var now = Due.AddSeconds(30).AddTicks(1);
        var renewal = Renewal(tenant, new Clock(now));
        Task<DateTimeOffset?> Renew() => renewal.TryRenewAsync(lease.JobId, lease.Token);
        var results = await Task.WhenAll(Renew(), Renew());
        var until = now.AddMinutes(1).AddTicks(9);
        Assert.Equal(until, Assert.Single(results, value => value.HasValue));
        Assert.Null(await Renewal(tenant, new Clock(Due)).TryRenewAsync(lease.JobId, lease.Token));
        Assert.True(original.RecoverExpiredLease(lease.Until));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        Assert.Null(await Claim(tenant, lease.Until));
        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(until, job.LeaseUntil);
        Assert.Equal(lease.Token, job.LeaseToken);
        Assert.Equal(1, job.Attempts);
        Assert.Equal(JobState.Running, job.State);
        Assert.Empty(await db.JobReceipts.ToArrayAsync());
        Assert.Equal(0, await EffectCount(db, tenant));
        await using var ops = fixture.OperationsContext();
        var events = await ops.Audit.Where(a => a.TenantId == tenant && a.EntityId == lease.JobId).ToArrayAsync();
        Assert.Equal(3, events.Length);
        var renewed = Assert.Single(events, e => e.ChangedProperties is [nameof(IntegrationJob.LeaseUntil)]);
        Assert.True(await ops.Outbox.AnyAsync(o => o.EventId == renewed.Id));
    }

    [Fact]
    public async Task Renewal_rejects_missing_foreign_expired_replaced_and_cancelled_leases()
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        var other = Guid.NewGuid();
        var foreign = await StartProbe(other);
        var now = new Clock(Due.AddSeconds(10));
        Assert.Throws<InvalidOperationException>(() => Renewal(null, now));
        var service = Renewal(tenant, now);
        Assert.Null(await service.TryRenewAsync(Guid.Empty, lease.Token));
        Assert.Null(await service.TryRenewAsync(lease.JobId, Guid.Empty));
        Assert.Null(await service.TryRenewAsync(Guid.NewGuid(), lease.Token));
        Assert.Null(await service.TryRenewAsync(foreign.JobId, foreign.Token));
        Assert.Null(await service.TryRenewAsync(lease.JobId, foreign.Token));
        Assert.Null(await Renewal(tenant, new Clock(lease.Until)).TryRenewAsync(lease.JobId, lease.Token));
        Assert.Null(await Claim(tenant, lease.Until));
        Assert.Null(await service.TryRenewAsync(lease.JobId, lease.Token));
        var retry = lease.Until.AddSeconds(5);
        var current = Assert.IsType<JobLease>(await Claim(tenant, retry));
        var later = Renewal(tenant, new Clock(retry.AddSeconds(1)));
        Assert.Null(await later.TryRenewAsync(lease.JobId, lease.Token));
        var cancel = Cancel(tenant, lease.JobId);
        var renew = later.TryRenewAsync(lease.JobId, current.Token);
        Assert.Equal(JobState.Cancelled, await cancel.WaitAsync(Guard));
        await renew.WaitAsync(Guard);
        Assert.Null(await later.TryRenewAsync(lease.JobId, current.Token));
        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(JobState.Cancelled, job.State);
        Assert.Null(job.LeaseUntil);
        Assert.Null(job.LeaseToken);
    }

    private sealed class LockProbe : DbCommandInterceptor
    {
        public TaskCompletionSource<int> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            Started.TrySetResult(((Npgsql.NpgsqlConnection)command.Connection!).ProcessID);
            return ValueTask.FromResult(result);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Renewal_checks_expiry_after_waiting_for_the_job_lock(bool expired)
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        await using var db = fixture.IntegrationsContext(tenant);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM integrations.jobs WHERE \"TenantId\" = {tenant} AND \"Id\" = {lease.JobId} FOR UPDATE");
        var probe = new LockProbe();
        var clock = new AdjustableClock { Now = Due.AddSeconds(10) };
        var renew = Renewal(tenant, clock, probe).TryRenewAsync(lease.JobId, lease.Token);
        var pid = await probe.Started.Task.WaitAsync(Guard);
        using var guard = new CancellationTokenSource(Guard);
        // Wait for PostgreSQL to confirm this transaction actually blocks the renewing session.
        while (!await db.Database.SqlQuery<bool>(
            $"SELECT pg_backend_pid() = ANY(pg_blocking_pids({pid})) AS \"Value\"").SingleAsync(guard.Token))
            await Task.Delay(10, guard.Token);
        Assert.False(renew.IsCompleted);
        Assert.Null(await Claim(tenant, lease.Until).WaitAsync(Guard));
        clock.Now = expired ? lease.Until : lease.Until.AddTicks(-1);
        await tx.CommitAsync();
        DateTimeOffset? expected = expired ? null : lease.Until.AddMinutes(1);
        Assert.Equal(expected, await renew.WaitAsync(Guard));
        Assert.Equal(expected ?? lease.Until, (await db.Jobs.SingleAsync()).LeaseUntil);
    }

    private sealed class ExpireAfterSave(AdjustableClock clock, DateTimeOffset expiry) : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data, int result,
            CancellationToken ct = default)
        {
            clock.Now = expiry;
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Expiry_before_commit_rolls_back_renewal_and_evidence()
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        var clock = new AdjustableClock { Now = lease.Until.AddTicks(-1) };
        var renewal = Renewal(tenant, clock, new ExpireAfterSave(clock, lease.Until));
        Assert.Null(await renewal.TryRenewAsync(lease.JobId, lease.Token));
        Assert.Equal(lease.Until, clock.Now);
        await using var db = fixture.IntegrationsContext(tenant);
        Assert.Equal(lease.Until, (await db.Jobs.SingleAsync()).LeaseUntil);
        await using var ops = fixture.OperationsContext();
        Assert.Equal(2, await ops.Audit.CountAsync(a => a.TenantId == tenant && a.EntityId == lease.JobId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Renewal_during_the_effect_neither_duplicates_it_nor_resets_the_attempt_timer(bool timeout)
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        var clock = new AttemptClock();
        var effect = new PausedEffect(new ProbeEffect(payload.Reference), false);
        var run = Run(tenant, lease, clock, effect);
        var service = Renewal(tenant, new Clock(Due.AddSeconds(5)));
        try
        {
            await effect.Entered.Task.WaitAsync(Guard);
            Assert.Equal(lease.Until.AddSeconds(5), await service.TryRenewAsync(lease.JobId, lease.Token).WaitAsync(Guard));
            if (timeout) clock.Expire();
        }
        finally { effect.Release.TrySetResult(); }
        Assert.Equal(timeout ? AttemptOutcome.RetryScheduled : AttemptOutcome.Succeeded, await run.WaitAsync(Guard));
        Assert.Null(await service.TryRenewAsync(lease.JobId, lease.Token));
        Assert.False(await Complete(tenant, lease, clock));
        await using var db = fixture.IntegrationsContext(tenant);
        Assert.Equal(timeout ? 0 : 1, await EffectCount(db, tenant));
        Assert.Equal(timeout ? 0 : 1, await db.JobReceipts.CountAsync());
        if (timeout) Assert.Equal(JobFailure.Timeout, (await db.Jobs.SingleAsync()).Failure);
    }
}
