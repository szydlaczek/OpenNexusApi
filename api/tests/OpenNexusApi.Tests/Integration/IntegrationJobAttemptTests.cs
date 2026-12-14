using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class IntegrationJobTests
{
    private Task<AttemptOutcome> Run(Guid tenant, JobLease lease, TimeProvider clock, ILocalProbeEffect effect,
        CancellationToken stopping = default) =>
        new ProbeJobCompletion(new DbContextOptionsBuilder<IntegrationsDbContext>()
            .UseNpgsql(fixture.ConnectionString).Options, new Scope(tenant), clock, effect)
            .RunAttemptAsync(lease.JobId, lease.Token, stopping);

    private ILocalProbeEffect Throwing(bool transient) =>
        new ProbeEffect(payload.Reference, () => throw new ProbeEffectException(transient));

    [Fact]
    public async Task AC04_transient_attempts_back_off_then_stop_without_committing_partial_work()
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        var now = Due;
        await using var db = fixture.IntegrationsContext(tenant);
        foreach (var delay in new[] { 5, 10, 0 })
        {
            var result = await Run(tenant, lease, new Clock(now), Throwing(true));
            var job = await db.Jobs.AsNoTracking().SingleAsync();
            Assert.Equal(JobFailure.Transient, job.Failure);
            Assert.Null(job.LeaseToken);
            Assert.Null(job.LeaseUntil);
            Assert.Equal(lease.Attempt, job.Attempts);
            if (delay == 0)
            {
                Assert.Equal(AttemptOutcome.Failed, result);
                Assert.Equal(JobState.Failed, job.State);
                Assert.Equal(3, job.Attempts);
                Assert.Null(await Claim(tenant, now.AddDays(1)));
                break;
            }
            Assert.Equal(AttemptOutcome.RetryScheduled, result);
            Assert.Equal(JobState.Pending, job.State);
            now = now.AddSeconds(delay);
            Assert.Equal(now, job.AvailableAt);
            Assert.Null(await Claim(tenant, now.AddMilliseconds(-1)));
            lease = Assert.IsType<JobLease>(await Claim(tenant, now));
        }
        Assert.Empty(await db.JobReceipts.ToArrayAsync());
        Assert.Equal(0, await EffectCount(db, tenant));
    }

    [Fact]
    public async Task AC04_abandoned_leases_cannot_issue_a_fourth_attempt()
    {
        var tenant = Guid.NewGuid();
        var first = await StartProbe(tenant);
        Assert.Null(await Claim(tenant, first.Until));
        var second = Assert.IsType<JobLease>(await Claim(tenant, first.Until.AddSeconds(5)));
        var discovery = second.Until.AddHours(1);
        Assert.Null(await Claim(tenant, discovery));
        Assert.Null(await Claim(tenant, discovery.AddSeconds(10).AddTicks(-1)));
        var last = Assert.IsType<JobLease>(await Claim(tenant, discovery.AddSeconds(10)));
        Assert.Equal(3, last.Attempt);
        Assert.Null(await Claim(tenant, last.Until));
        Assert.Null(await Claim(tenant, last.Until.AddDays(1)));
        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(3, job.Attempts);
        Assert.Equal(JobFailure.LeaseExpired, job.Failure);
        Assert.Equal(JobState.Failed, job.State);
    }

    [Fact]
    public async Task Cancellation_during_abandonment_backoff_stops_recovery_for_this_tenant()
    {
        var tenant = Guid.NewGuid();
        var first = await StartProbe(tenant);
        Assert.Null(await Claim(tenant, first.Until));
        var clock = new Clock(first.Until.AddSeconds(1));
        var options = new DbContextOptionsBuilder<IntegrationsDbContext>().UseNpgsql(fixture.ConnectionString).Options;
        Assert.Null(await new IntegrationJobCancellation(options, new Scope(Guid.NewGuid()), clock).CancelAsync(first.JobId));
        Assert.Equal(JobState.Cancelled, await new IntegrationJobCancellation(options, new Scope(tenant), clock)
            .CancelAsync(first.JobId));
        Assert.Null(await Claim(tenant, first.Until.AddSeconds(5)));
        await using var db = fixture.IntegrationsContext(tenant);
        Assert.Equal(1, (await db.Jobs.SingleAsync()).Attempts);
        Assert.Empty(await db.JobReceipts.ToArrayAsync());
        Assert.Equal(0, await EffectCount(db, tenant));
    }

    [Fact]
    public async Task AC04_only_a_current_lease_can_record_a_permanent_failure()
    {
        var tenant = Guid.NewGuid();
        var first = await StartProbe(tenant);
        var now = new Clock(Due);
        Assert.Equal(AttemptOutcome.LeaseLost, await Run(Guid.NewGuid(), first, now, Throwing(false)));
        var clock = new AdjustableClock();
        Assert.Equal(AttemptOutcome.LeaseLost, await Run(tenant, first, clock, new ProbeEffect(payload.Reference, () =>
        {
            clock.Now = first.Until;
            throw new ProbeEffectException(false);
        })));
        Assert.Null(await Claim(tenant, first.Until));
        clock.Now = first.Until.AddSeconds(5);
        var next = Assert.IsType<JobLease>(await Claim(tenant, clock.Now));
        Assert.Equal(AttemptOutcome.LeaseLost, await Run(tenant, first, clock, Throwing(false)));
        Assert.Equal(AttemptOutcome.Failed, await Run(tenant, next, clock, Throwing(false)));
        Assert.Null(await Claim(tenant, next.Until));
        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(JobFailure.Permanent, job.Failure);
        Assert.Equal(2, job.Attempts);
        Assert.Equal(0, await EffectCount(db, tenant));
    }

    [Fact]
    public async Task AC04_success_and_retry_cannot_both_win_the_same_lease()
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        var clock = new Clock(Due);
        var results = await Task.WhenAll(Run(tenant, lease, clock, Throwing(true)),
            Run(tenant, lease, clock, new ProbeEffect(payload.Reference)));
        Assert.Single(results, r => r == AttemptOutcome.LeaseLost);
        var won = Assert.Single(results, r => r != AttemptOutcome.LeaseLost);
        await using var db = fixture.IntegrationsContext(tenant);
        var success = won == AttemptOutcome.Succeeded;
        Assert.Equal(success ? JobState.Succeeded : JobState.Pending, (await db.Jobs.SingleAsync()).State);
        Assert.Equal(success ? 1 : 0, await EffectCount(db, tenant));
        Assert.Equal(success ? 1 : 0, await db.JobReceipts.CountAsync());
    }

    // Drive the actual CancellationTokenSource timer without sleeping.
    internal sealed class AttemptClock : TimeProvider
    {
        private DateTimeOffset now = Due;
        public override DateTimeOffset GetUtcNow() => now;
        public Action Expire { get; private set; } = null!;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(TimeSpan.FromSeconds(15), dueTime);
            Expire = () => { now += dueTime; callback(state); };
            return new Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);
        }
    }

    private sealed class LateEffect(ProbeEffect insert, Action interrupt, bool cooperate) : ILocalProbeEffect
    {
        public bool ObservedCancellation { get; private set; }

        public async Task ApplyAsync(IntegrationsDbContext db, Guid tenant, ProbeJob payload, CancellationToken ct)
        {
            await insert.ApplyAsync(db, tenant, payload, ct);
            interrupt();
            ObservedCancellation = ct.IsCancellationRequested;
            if (cooperate) ct.ThrowIfCancellationRequested();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AC04_timeout_rolls_back_even_a_late_return_then_allows_one_success(bool cooperate)
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        var clock = new AttemptClock();
        var effect = new LateEffect(new ProbeEffect(payload.Reference), () => clock.Expire(), cooperate);
        Assert.Equal(AttemptOutcome.RetryScheduled, await Run(tenant, lease, clock, effect));
        Assert.True(effect.ObservedCancellation);
        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.AsNoTracking().SingleAsync();
        Assert.Equal(JobFailure.Timeout, job.Failure);
        Assert.Equal(Due.AddSeconds(20), job.AvailableAt);
        Assert.Equal(0, await EffectCount(db, tenant));
        Assert.Empty(await db.JobReceipts.ToArrayAsync());
        var next = Assert.IsType<JobLease>(await Claim(tenant, job.AvailableAt));
        Assert.Equal(AttemptOutcome.Succeeded, await Run(tenant, next, new Clock(job.AvailableAt), new ProbeEffect(payload.Reference)));
        Assert.Null((await db.Jobs.SingleAsync()).Failure);
        Assert.Equal(1, await EffectCount(db, tenant));
        Assert.Single(await db.JobReceipts.ToArrayAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AC04_shutdown_leaves_the_lease_for_recovery_even_on_timeout(bool timeout)
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        var clock = new AttemptClock();
        using var stop = new CancellationTokenSource();
        var effect = new LateEffect(new ProbeEffect(payload.Reference), () =>
        {
            if (timeout) clock.Expire();
            stop.Cancel();
        }, false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(tenant, lease, clock, effect, stop.Token));
        Assert.True(effect.ObservedCancellation);
        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.SingleAsync();
        Assert.Null(job.Failure);
        Assert.Equal(lease.Token, job.LeaseToken);
        Assert.Equal(JobState.Running, job.State);
        Assert.Equal(0, await EffectCount(db, tenant));
        Assert.Empty(await db.JobReceipts.ToArrayAsync());
        Assert.Null(await Claim(tenant, lease.Until));
        Assert.Equal(2, (await Claim(tenant, lease.Until.AddSeconds(5)))?.Attempt);
    }
}
