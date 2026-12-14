using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class IntegrationJobTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    private Task<JobState?> Cancel(Guid? tenant, Guid id) =>
        new IntegrationJobCancellation(new DbContextOptionsBuilder<IntegrationsDbContext>()
            .UseNpgsql(fixture.ConnectionString).Options, new Scope(tenant), new Clock(Due)).CancelAsync(id);

    [Fact]
    public async Task AC05_pending_cancellation_is_tenant_scoped_idempotent_and_prevents_claim()
    {
        var tenant = Guid.NewGuid();
        using var seed = fixture.Client(tenant);
        var id = await Enqueue(tenant);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Cancel(null, id));
        Assert.Null(await Cancel(Guid.NewGuid(), id));
        var outcomes = await Task.WhenAll(Cancel(tenant, id), Cancel(tenant, id));
        Assert.All(outcomes, state => Assert.Equal(JobState.Cancelled, state));
        Assert.Equal(id, await Enqueue(tenant));
        Assert.Null(await Claim(tenant, Due.AddDays(1)));
        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(0, job.Attempts);
        Assert.Equal(Due, job.CancellationRequestedAt);
        await using var ops = fixture.OperationsContext();
        Assert.Equal(2, await ops.Audit.CountAsync(a => a.TenantId == tenant && a.EntityId == id));
    }

    [Fact]
    public async Task AC05_retry_can_be_cancelled_and_a_permanent_failure_stays_failed()
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        Assert.Equal(AttemptOutcome.RetryScheduled, await Run(tenant, lease, new Clock(Due), Throwing(true)));
        Assert.Equal(JobState.Cancelled, await Cancel(tenant, lease.JobId));
        Assert.Null(await Claim(tenant, lease.Until));
        await using var db = fixture.IntegrationsContext(tenant);
        var cancelled = await db.Jobs.SingleAsync();
        Assert.Equal(1, cancelled.Attempts);
        Assert.Null(cancelled.Failure);

        var id = await new IntegrationJobQueue(db).EnqueueAsync(payload, "permanent", Due);
        var final = Assert.IsType<JobLease>(await Claim(tenant, Due));
        Assert.Equal(AttemptOutcome.Failed, await Run(tenant, final, new Clock(Due), Throwing(false)));
        Assert.Equal(JobState.Failed, await Cancel(tenant, id));
        Assert.Equal(0, await EffectCount(db, tenant));
    }

    private sealed class PausedEffect(ProbeEffect insert, bool cooperate) : ILocalProbeEffect
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Signalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task ApplyAsync(IntegrationsDbContext db, Guid tenantId, ProbeJob payload, CancellationToken ct)
        {
            await insert.ApplyAsync(db, tenantId, payload, ct);
            using var registration = ct.Register(() => Signalled.TrySetResult());
            Entered.SetResult();
            if (cooperate)
            {
                await Signalled.Task.WaitAsync(Guard);
                ct.ThrowIfCancellationRequested();
            }
            else await Release.Task.WaitAsync(Guard);
        }
    }

    [Theory]
    [InlineData("cooperative")]
    [InlineData("late")]
    [InlineData("timeout")]
    [InlineData("shutdown")]
    public async Task AC05_cancellation_commits_while_effect_waits_and_prevents_partial_results(string scenario)
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        var clock = new AttemptClock();
        var effect = new PausedEffect(new ProbeEffect(payload.Reference), scenario == "cooperative");
        using var stop = new CancellationTokenSource();
        var run = Run(tenant, lease, clock, effect, stop.Token);
        try
        {
            await effect.Entered.Task.WaitAsync(Guard);
            Assert.Null(await Cancel(Guid.NewGuid(), lease.JobId));
            Assert.False(effect.Signalled.Task.IsCompleted);
            Assert.Equal(JobState.Cancelled, await Cancel(tenant, lease.JobId).WaitAsync(Guard));
            await effect.Signalled.Task.WaitAsync(Guard);
            Assert.Null(await Claim(tenant, lease.Until));
            if (scenario == "timeout") clock.Expire();
            if (scenario == "shutdown") stop.Cancel();
        }
        finally { effect.Release.TrySetResult(); }

        Assert.Equal(AttemptOutcome.Cancelled, await run.WaitAsync(Guard));
        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(JobState.Cancelled, job.State);
        Assert.Equal(Due, job.CancellationRequestedAt);
        Assert.Equal(1, job.Attempts);
        Assert.Null(job.LeaseToken);
        Assert.Null(job.LeaseUntil);
        Assert.Null(job.Failure);
        Assert.Empty(await db.JobReceipts.ToArrayAsync());
        Assert.Equal(0, await EffectCount(db, tenant));
        Assert.Equal(AttemptOutcome.Cancelled, await Run(tenant, lease, new Clock(Due), Throwing(true)));
        await using var ops = fixture.OperationsContext();
        Assert.Equal(3, await ops.Audit.CountAsync(a => a.TenantId == tenant && a.EntityId == job.Id));
    }

    [Fact]
    public async Task AC05_durable_cancellation_wins_even_without_a_local_signal()
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        var effect = new PausedEffect(new ProbeEffect(payload.Reference), false);
        var run = Run(tenant, lease, new Clock(Due), effect);
        await effect.Entered.Task.WaitAsync(Guard);
        // Model another process committing the transition without sharing the signal registry.
        await using var writer = fixture.IntegrationsContext(tenant);
        var job = await writer.Jobs.SingleAsync();
        job.Cancel(Due);
        await writer.SaveChangesAsync().WaitAsync(Guard);
        Assert.False(effect.Signalled.Task.IsCompleted);
        effect.Release.SetResult();
        Assert.Equal(AttemptOutcome.Cancelled, await run.WaitAsync(Guard));
        Assert.Equal(0, await EffectCount(writer, tenant));
        Assert.Empty(await writer.JobReceipts.ToArrayAsync());
    }

    private sealed class CommitGate : DbTransactionInterceptor
    {
        public TaskCompletionSource Locked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            Locked.SetResult();
            await Release.Task.WaitAsync(Guard, cancellationToken);
            return result;
        }
    }

    [Fact]
    public async Task AC05_completion_under_the_final_lock_wins_over_late_cancellation()
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        var gate = new CommitGate();
        var runner = new ProbeJobCompletion(new DbContextOptionsBuilder<IntegrationsDbContext>()
            .UseNpgsql(fixture.ConnectionString).AddInterceptors(gate).Options, new Scope(tenant),
            new Clock(Due), new ProbeEffect(payload.Reference));
        var run = runner.RunAttemptAsync(lease.JobId, lease.Token);
        await gate.Locked.Task.WaitAsync(Guard);
        var cancel = Cancel(tenant, lease.JobId);
        var renewal = Renewal(tenant, new Clock(Due.AddSeconds(1))).TryRenewAsync(lease.JobId, lease.Token);
        gate.Release.SetResult();
        Assert.Null(await renewal.WaitAsync(Guard));
        Assert.Equal(AttemptOutcome.Succeeded, await run.WaitAsync(Guard));
        Assert.Equal(JobState.Succeeded, await cancel.WaitAsync(Guard));
        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Null(job.CancellationRequestedAt);
        Assert.Single(await db.JobReceipts.ToArrayAsync());
        Assert.Equal(1, await EffectCount(db, tenant));
    }
}
