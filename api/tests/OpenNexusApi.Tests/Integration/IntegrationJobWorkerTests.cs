using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenNexus.Modules.Directory;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Features;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;
using OpenNexus.Platform.Security;
using OpenNexusApi.Tests.Infrastructure;
using static OpenNexusApi.Tests.Integration.IntegrationJobWorkerTests;

namespace OpenNexusApi.Tests.Integration;

public sealed class IntegrationJobWorkerTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddYears(60);
    private static Guid Tenant(int id) => new(id, 0, 0, new byte[8]);
    private sealed record Scope(Guid? TenantId) : ITenantContext;

    // Drive scheduler waits explicitly. Attempt deadlines still use the real cancellation timer.
    internal sealed class SchedulerClock(DateTimeOffset start) : TimeProvider
    {
        private long elapsed;
        public override DateTimeOffset GetUtcNow() => start.AddTicks(Interlocked.Read(ref elapsed));
        private readonly Channel<(TimeSpan Delay, Action Advance)> waits = Channel.CreateUnbounded<(TimeSpan, Action)>();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime == TimeSpan.FromSeconds(15)) return base.CreateTimer(callback, state, dueTime, period);
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            var timer = new Timer(callback, state, Timeout.Infinite, Timeout.Infinite);
            waits.Writer.TryWrite((dueTime, () =>
            {
                Interlocked.Add(ref elapsed, dueTime.Ticks);
                callback(state);
            }));
            return timer;
        }

        public async Task<Action> WaitForDelay(int milliseconds)
        {
            var step = await waits.Reader.ReadAsync().AsTask().WaitAsync(Guard);
            Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), step.Delay);
            return step.Advance;
        }
    }

    private sealed class Effect(Func<CancellationToken, Task> during) : ILocalProbeEffect
    {
        public Task ApplyAsync(IntegrationsDbContext db, Guid tenantId, ProbeJob payload, CancellationToken ct) =>
            new IntegrationJobAccessTests.Effect(() => during(ct)).ApplyAsync(db, tenantId, payload, ct);
    }

    private IHost Build(SchedulerClock clock, Func<CancellationToken, Task>? during = null, ProbeLogs? logs = null) =>
        BuildWorker(fixture, clock, during, logs);

    internal static IHost BuildWorker(ApiFixture fixture, SchedulerClock clock,
        Func<CancellationToken, Task>? during = null, ProbeLogs? logs = null, bool humanProbe = false)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration["ConnectionStrings:Postgres"] = fixture.ConnectionString;
        var services = builder.Services;
        if (logs is not null) builder.Logging.AddProvider(logs);
        services.AddHttpContextAccessor();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<ITenantContext>(new Scope(null));
        services.AddSingleton<PermissionCatalog>();
        if (humanProbe) services.AddPermissions([UserProbeAccess.Permission]);
        new DirectoryModule().RegisterServices(services, builder.Configuration);
        services.AddDbContext<IntegrationsDbContext>(o => o.UseNpgsql(fixture.ConnectionString));
        services.AddScoped<ILocalProbeEffect>(_ => new Effect(during ?? (_ => Task.CompletedTask)));
        services.AddSingleton<IntegrationJobDispatcher>();
        services.AddHostedService<IntegrationJobWorker>();
        return builder.Build();
    }

    private async Task Seed(int id)
    {
        using var client = fixture.Client(Tenant(id));
        await using var db = fixture.IntegrationsContext(Tenant(id));
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS user_probe_effects (tenant_id uuid NOT NULL)");
        await new IntegrationJobQueue(db).EnqueueAsync(new(Guid.NewGuid()), "test-key", Now);
    }

    private async Task Verify(int id, JobState state)
    {
        var tenant = Tenant(id);
        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(state, job.State);
        Assert.Equal(state == JobState.Succeeded ? 1 : 0, await db.JobReceipts.CountAsync());
        Assert.Equal(state == JobState.Succeeded ? 1 : 0, await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM user_probe_effects WHERE tenant_id = {tenant}").SingleAsync());
    }

    [Fact]
    public void Api_host_has_no_probe_worker_effect_or_permission()
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        Assert.DoesNotContain(services.GetServices<IHostedService>(), s => s is IntegrationJobWorker);
        Assert.Empty(services.GetServices<ILocalProbeEffect>());
        Assert.False(services.GetRequiredService<PermissionCatalog>().Contains(UserProbeAccess.Permission));
    }

    [Fact]
    public async Task Fresh_hosts_resume_after_a_full_page_and_recover_an_interrupted_lease_once()
    {
        await Seed(11);
        await Seed(12);
        await Seed(13);
        var clock = new SchedulerClock(Now);
        using (var host = Build(clock))
        {
            await host.StartAsync();
            await clock.WaitForDelay(250);
            await Verify(11, JobState.Succeeded);
            await Verify(12, JobState.Succeeded);
            await Verify(13, JobState.Pending);
            await host.StopAsync(Guard);
        }

        await Seed(10); // Eligible behind the persisted cursor.
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var host = Build(new SchedulerClock(Now), ct =>
        {
            entered.SetResult();
            return Task.Delay(Timeout.Infinite, ct);
        }))
        {
            await host.StartAsync();
            await entered.Task.WaitAsync(Guard);
            await host.StopAsync(Guard);
        }
        await Verify(10, JobState.Pending);
        await Verify(13, JobState.Running);

        var resumed = new SchedulerClock(Now.AddMinutes(1));
        using var restart = Build(resumed);
        await restart.StartAsync();
        var advance = await resumed.WaitForDelay(2000);
        await Verify(13, JobState.Pending);
        advance();
        advance = await resumed.WaitForDelay(2000);
        await Verify(10, JobState.Succeeded);
        advance();
        advance = await resumed.WaitForDelay(2000);
        await Verify(13, JobState.Pending);
        advance();
        await resumed.WaitForDelay(2000);
        await restart.StopAsync(Guard);
        await Verify(13, JobState.Succeeded);
        await Verify(11, JobState.Succeeded);
    }

    [Fact]
    public async Task Competing_host_can_advance_while_one_effect_waits_and_conflict_and_idle_both_delay()
    {
        await Seed(21);
        await Seed(22);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowClock = new SchedulerClock(Now);
        var logs = new ProbeLogs();
        using var capture = new ProbeLogs.Capture(logs);
        using var slow = Build(slowClock, ct =>
        {
            entered.SetResult();
            return release.Task.WaitAsync(Guard, ct);
        }, logs);
        await slow.StartAsync();
        await entered.Task.WaitAsync(Guard);
        await Verify(22, JobState.Pending);
        var fastClock = new SchedulerClock(Now);
        using var fast = Build(fastClock);
        await fast.StartAsync();
        await fastClock.WaitForDelay(2000);
        await fast.StopAsync(Guard);
        await Verify(22, JobState.Succeeded);
        release.SetResult();
        var advance = await slowClock.WaitForDelay(1000);
        Assert.Contains(capture, e => e.Text.Contains("job_checkpoint_conflict"));
        advance();
        await slowClock.WaitForDelay(2000);
        await Seed(23);
        await slow.StopAsync(Guard);
        await Verify(21, JobState.Succeeded);
        await Verify(23, JobState.Pending);
        var next = new SchedulerClock(Now);
        using var restart = Build(next);
        await restart.StartAsync();
        await next.WaitForDelay(2000);
        await restart.StopAsync(Guard);
        await Verify(23, JobState.Succeeded);
    }

    [Fact]
    public async Task Unexpected_failure_logs_only_a_code_and_waits_before_more_work()
    {
        await Seed(31);
        await Seed(32);
        var marker = Guid.NewGuid().ToString("N");
        var clock = new SchedulerClock(Now);
        var logs = new ProbeLogs();
        using var capture = new ProbeLogs.Capture(logs);
        var calls = 0;
        using (var host = Build(clock, _ => ++calls == 1 ? throw new IOException(marker) : Task.CompletedTask, logs))
        {
            await host.StartAsync();
            var advance = await clock.WaitForDelay(5000);
            await Verify(31, JobState.Running);
            await Verify(32, JobState.Pending);
            var entry = Assert.Single(capture, e => e.Category == typeof(IntegrationJobWorker).FullName);
            Assert.Contains("job_dispatch_error", entry.Text);
            Assert.DoesNotContain(capture, e => e.Text.Contains(marker) || e.Text.Contains(nameof(IOException)));
            advance();
            await clock.WaitForDelay(2000);
            await host.StopAsync(Guard);
        }
        await Verify(32, JobState.Succeeded);
        var recovery = new SchedulerClock(Now.AddMinutes(1));
        using var retry = Build(recovery);
        await retry.StartAsync();
        for (var i = 0; i < 3; i++) (await recovery.WaitForDelay(2000))();
        await recovery.WaitForDelay(2000);
        await retry.StopAsync(Guard);
        await Verify(31, JobState.Succeeded);
    }
}

// Separate database and permission catalog keep the ordinary API fixture unchanged.
public sealed class IntegrationJobHumanWorkerTests(UserProbeFixture fixture) : IClassFixture<UserProbeFixture>
{
    [Fact]
    public async Task Restart_rechecks_one_signed_identity_in_each_tenant_and_never_replays_terminal_jobs()
    {
        var revoked = new Guid(1, 0, 0, new byte[8]);
        var retained = new Guid(2, 0, 0, new byte[8]);
        const string permission = UserProbeAccess.Permission;
        using var first = fixture.Client(revoked, [permission]);
        await using var directory = fixture.DirectoryContext(revoked);
        var subject = await directory.Memberships.Select(m => m.User.Subject).SingleAsync();
        await using (var other = fixture.DirectoryContext(retained))
        {
            var profile = await other.Users.SingleAsync(u => u.Issuer == ApiFixture.Issuer && u.Subject == subject);
            other.Tenants.Add(Tenant.Create("Other tenant", retained));
            var actor = new DirectoryActor(retained, false, [permission]);
            var role = Role.Create(retained, "Probe", [permission], actor);
            other.Memberships.Add(Membership.Create(retained, profile, [role], actor));
            await other.SaveChangesAsync();
        }
        using var second = fixture.IdentityClient(subject, retained, additionalClaims: [new("permission", permission)]);
        var request = new EnqueueUserProbeCommand(Guid.NewGuid());
        var guard = TimeSpan.FromSeconds(10);
        await using (var setup = fixture.IntegrationsContext(retained))
            await setup.Database.ExecuteSqlRawAsync("CREATE TABLE user_probe_effects (tenant_id uuid NOT NULL)");
        var idle = new SchedulerClock(DateTimeOffset.UnixEpoch);
        Guid deniedId, allowedId;
        using (var host = BuildWorker(fixture, idle, humanProbe: true))
        {
            await host.StartAsync();
            await idle.WaitForDelay(2000); // Hold the initial worker between pages while both JWTs are authenticated.
            deniedId = await IntegrationJobAccessTests.Enqueue(fixture, first, request);
            allowedId = await IntegrationJobAccessTests.Enqueue(fixture, second, request);
            await host.StopAsync(guard);
        }
        Assert.NotEqual(deniedId, allowedId);
        var removed = await directory.Roles.SingleAsync();
        removed.Update(removed.Version, removed.Name, [], new DirectoryActor(revoked, false, [permission]));
        await directory.SaveChangesAsync();
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() => IntegrationJobAccessTests.Enqueue(fixture, first, request));
        Assert.Equal(allowedId, await IntegrationJobAccessTests.Enqueue(fixture, second, request));

        async Task<DateTimeOffset> Verify(Guid tenant, Guid id, JobState expected)
        {
            await using var db = fixture.IntegrationsContext(tenant);
            var job = await db.Jobs.SingleAsync();
            Assert.Equal(id, job.Id);
            Assert.Equal(IntegrationJob.UserProbeKind, job.Kind);
            Assert.Equal(ApiFixture.Issuer, job.ActorIssuer);
            Assert.Equal(subject, job.ActorSubject);
            Assert.Equal(expected, job.State);
            Assert.Equal(expected == JobState.Pending ? 0 : 1, job.Attempts);
            Assert.Equal(expected == JobState.Failed ? JobFailure.Permanent : (JobFailure?)null, job.Failure);
            var receipts = await db.JobReceipts.ToArrayAsync();
            if (expected == JobState.Succeeded) Assert.Equal(id, Assert.Single(receipts).JobId);
            else Assert.Empty(receipts);
            Assert.Equal(expected == JobState.Succeeded ? 1 : 0, await db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM user_probe_effects WHERE tenant_id = {tenant}").SingleAsync());
            return job.AvailableAt;
        }

        var deniedDue = await Verify(revoked, deniedId, JobState.Pending);
        var allowedDue = await Verify(retained, allowedId, JobState.Pending);
        var due = deniedDue > allowedDue ? deniedDue : allowedDue;
        var calls = 0;
        Task CountCall(CancellationToken _) { Interlocked.Increment(ref calls); return Task.CompletedTask; }

        var ready = new SchedulerClock(due);
        using (var host = BuildWorker(fixture, ready, CountCall, humanProbe: true))
        {
            await host.StartAsync();
            await ready.WaitForDelay(250);
            await host.StopAsync(guard);
        }
        await Verify(revoked, deniedId, JobState.Failed);
        await Verify(retained, allowedId, JobState.Succeeded);
        Assert.Equal(1, calls);

        var resumed = new SchedulerClock(due.AddMinutes(2));
        using var restart = BuildWorker(fixture, resumed, CountCall, humanProbe: true);
        await restart.StartAsync();
        var wrap = await resumed.WaitForDelay(2000);
        wrap(); // An empty tail alone would never revisit either tenant. Scan again from the beginning.
        await resumed.WaitForDelay(2000);
        await restart.StopAsync(guard);
        await Verify(revoked, deniedId, JobState.Failed);
        await Verify(retained, allowedId, JobState.Succeeded);
        Assert.Equal(1, calls);
    }
}
