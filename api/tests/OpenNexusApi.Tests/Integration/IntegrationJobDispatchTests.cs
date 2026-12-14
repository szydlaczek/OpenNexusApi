using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Security;
using OpenNexusApi.Tests.Infrastructure;

namespace OpenNexusApi.Tests.Integration;

public sealed class DispatchFixture : ApiFixture
{
    internal Func<Task>? DuringEffect { get; set; }
    internal List<IntegrationJobAccessTests.Effect> Effects { get; } = [];

    public DispatchFixture() => ConfigureServices = services =>
    {
        services.AddPermissions([UserProbeAccess.Permission]);
        services.AddScoped<ILocalProbeEffect>(_ =>
        {
            var effect = new IntegrationJobAccessTests.Effect(DuringEffect);
            Effects.Add(effect);
            return effect;
        });
    };
}

public sealed class IntegrationJobDispatchTests(DispatchFixture fixture) : IClassFixture<DispatchFixture>
{
    private sealed record Scope(Guid? TenantId) : ITenantContext;
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // After signed enqueue, on an exact PostgreSQL time boundary.
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddHours(1);
    private static Guid Tenant(int n) => new(n, 0, 0, new byte[8]);
    private IntegrationJobDispatcher Dispatcher(DateTimeOffset now) =>
        new(fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>(), new Clock(now));

    private async Task<Guid> Seed(Guid tenant, string key)
    {
        using var client = fixture.Client(tenant);
        await using var db = fixture.IntegrationsContext(tenant);
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS user_probe_effects (tenant_id uuid NOT NULL)");
        return await new IntegrationJobQueue(db).EnqueueAsync(new(Guid.NewGuid()), key, Now);
    }

    private async Task Verify(Guid tenant, Guid jobId, JobState state, int effects)
    {
        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
        Assert.Equal(state, job.State);
        Assert.Equal(state == JobState.Succeeded, await db.JobReceipts.AnyAsync(r => r.JobId == jobId));
        Assert.Equal(effects, await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM user_probe_effects WHERE tenant_id = {tenant}").SingleAsync());
    }

    [Fact]
    public async Task One_visit_per_tenant_advances_past_a_missed_claim_and_rechecks_each_users_access()
    {
        var busy = Tenant(1);
        var cancelled = Tenant(2);
        var revoked = Tenant(3);
        var allowed = Tenant(4);
        var first = await Seed(busy, "first");
        await using var db = fixture.IntegrationsContext(busy);
        var next = await new IntegrationJobQueue(db).EnqueueAsync(new(Guid.NewGuid()), "next", Now.AddMinutes(1));
        var lost = await Seed(cancelled, "cancel");
        using var a = fixture.Client(revoked, [UserProbeAccess.Permission]);
        using var b = fixture.Client(allowed, [UserProbeAccess.Permission]);
        var denied = await IntegrationJobAccessTests.Enqueue(fixture, a, new(Guid.NewGuid()));
        var granted = await IntegrationJobAccessTests.Enqueue(fixture, b, new(Guid.NewGuid()));
        var time = Now.AddMinutes(1);
        var dispatcher = Dispatcher(time);
        fixture.Effects.Clear();
        fixture.DuringEffect = async () =>
        {
            // Both tenants are already on the page. Cancel the second before its claim.
            var options = new DbContextOptionsBuilder<IntegrationsDbContext>().UseNpgsql(fixture.ConnectionString).Options;
            Assert.Equal(JobState.Cancelled, await new IntegrationJobCancellation(options, new Scope(cancelled),
                new Clock(time)).CancelAsync(lost));
        };
        var page = await dispatcher.DispatchAsync(Guid.Empty, 2);
        fixture.DuringEffect = null;
        Assert.Equal(new DispatchPage(cancelled, false), page);
        await Verify(busy, first, JobState.Succeeded, 1);
        await Verify(busy, next, JobState.Pending, 1);
        await Verify(cancelled, lost, JobState.Cancelled, 0);

        // Abandon a user lease and revoke the grant during the persisted delay.
        var options = new DbContextOptionsBuilder<IntegrationsDbContext>().UseNpgsql(fixture.ConnectionString).Options;
        var abandoned = Assert.IsType<JobLease>(await new IntegrationJobClaimer(options, new Scope(revoked),
            new Clock(time)).ClaimAsync());
        Assert.Null(await new IntegrationJobClaimer(options, new Scope(revoked), new Clock(abandoned.Until)).ClaimAsync());
        await using var directory = fixture.DirectoryContext(revoked);
        var role = (await directory.Memberships.Include(m => m.Roles).ThenInclude(r => r.Role)
            .SingleAsync()).Roles.Single().Role;
        role.Update(role.Version, role.Name, [], new DirectoryActor(revoked, false, [UserProbeAccess.Permission]));
        await directory.SaveChangesAsync();
        dispatcher = Dispatcher(abandoned.Until.AddSeconds(5));
        var second = await dispatcher.DispatchAsync(page.LastVisited, 2);
        Assert.Equal(new DispatchPage(allowed, false), second);
        await Verify(revoked, denied, JobState.Failed, 0);
        await Verify(allowed, granted, JobState.Succeeded, 1);
        Assert.Equal(4, fixture.Effects.Distinct().Count());
        Assert.Equal(2, fixture.Effects.Count(e => e.Called));
        Assert.Equal(new DispatchPage(allowed, true), await dispatcher.DispatchAsync(second.LastVisited, 2));
        Assert.Equal(new DispatchPage(busy, true), await dispatcher.DispatchAsync(Guid.Empty, 2));
        await Verify(busy, next, JobState.Succeeded, 2);
    }

    [Fact]
    public async Task Shutdown_rolls_back_the_effect_and_stops_before_the_next_visit_then_a_fresh_call_recovers()
    {
        var interrupted = await Seed(Tenant(5), "interrupted");
        var untouched = await Seed(Tenant(6), "untouched");
        using var stop = new CancellationTokenSource();
        fixture.DuringEffect = () => { stop.Cancel(); return Task.CompletedTask; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Dispatcher(Now).DispatchAsync(Tenant(4), 2, stop.Token));
        fixture.DuringEffect = null;
        await Verify(Tenant(5), interrupted, JobState.Running, 0);
        await Verify(Tenant(6), untouched, JobState.Pending, 0);
        var resumed = await Dispatcher(Now.AddMinutes(1)).DispatchAsync(Tenant(4), 3);
        Assert.Equal(new DispatchPage(Tenant(6), true), resumed);
        await Verify(Tenant(5), interrupted, JobState.Pending, 0);
        await Verify(Tenant(6), untouched, JobState.Succeeded, 1);
        var retry = Now.AddMinutes(1).AddSeconds(5);
        Assert.Equal(new DispatchPage(Tenant(4), true), await Dispatcher(retry.AddTicks(-1)).DispatchAsync(Tenant(4), 3));
        Assert.Equal(new DispatchPage(Tenant(5), true), await Dispatcher(retry).DispatchAsync(Tenant(4), 3));
        await Verify(Tenant(5), interrupted, JobState.Succeeded, 1);
    }

    [Fact]
    public async Task Dispatch_rejects_an_ambient_http_request()
    {
        var accessor = fixture.Factory.Services.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        accessor.HttpContext = new DefaultHttpContext();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Dispatcher(Now).DispatchAsync(Guid.Empty, 1));
        }
        finally { accessor.HttpContext = previous; }
    }
}
