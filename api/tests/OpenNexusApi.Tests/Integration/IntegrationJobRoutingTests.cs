using System.Data.Common;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;
using OpenNexusApi.Tests.Infrastructure;

namespace OpenNexusApi.Tests.Integration;

public sealed class IntegrationJobRoutingTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private sealed record Scope(Guid? TenantId) : ITenantContext;
    private sealed class Clock(DateTimeOffset instant) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => instant;
    }
    private sealed class Actor : ICurrentUser, IAuditActor
    {
        public ClaimsPrincipal Principal => new(new ClaimsIdentity("test"));
        public AuditActor Current => new("issuer", "subject", "correlation");
    }

    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddYears(60);
    private readonly Clock clock = new(Now);
    private DbContextOptionsBuilder<IntegrationsDbContext> Options =>
        new DbContextOptionsBuilder<IntegrationsDbContext>().UseNpgsql(fixture.ConnectionString);

    [Fact]
    public async Task Routing_rejects_tenant_and_request_contexts_and_invalid_page_sizes()
    {
        var actor = new Actor();
        await using var scoped = fixture.IntegrationsContext(Guid.NewGuid());
        await using var request = new IntegrationsDbContext(Options.Options, new Scope(null), currentUser: actor);
        await using var attributed = new IntegrationsDbContext(Options.Options, new Scope(null), actor);
        foreach (var db in new[] { scoped, request, attributed })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.ReadDueJobTenantsAsync(clock, Guid.Empty, 1));
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.ReadCheckpointAsync(default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.TryAdvanceCheckpointAsync(0, Guid.NewGuid(), default));
        }

        await using var background = new IntegrationsDbContext(Options.Options, new Scope(null));
        foreach (var size in new[] { -1, 0, 65 })
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                background.ReadDueJobTenantsAsync(clock, Guid.Empty, size));
    }

    private sealed class Projection : DbCommandInterceptor
    {
        public int Reads { get; private set; }
        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            Assert.Equal(1, result.FieldCount);
            Assert.Equal("TenantId", result.GetName(0));
            Assert.Equal(typeof(Guid), result.GetFieldType(0));
            Reads++;
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Routing_pages_only_due_tenant_ids_without_claiming_or_publishing()
    {
        var tenants = Enumerable.Range(1, 6).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray();
        var (busy, user, expired, exhausted, later, terminal) =
            (tenants[0], tenants[1], tenants[2], tenants[3], tenants[4], tenants[5]);
        foreach (var tenant in tenants) fixture.Client(tenant).Dispose();

        IntegrationJob Job(Guid tenant) => IntegrationJob.Schedule(tenant, new(Guid.NewGuid()),
            $"private-{Guid.NewGuid():N}", Now.AddMinutes(-5));
        var human = IntegrationJob.ScheduleUserProbe(user, new(Guid.NewGuid()), "private-issuer", "private-subject", Now);
        var stale = Job(expired);
        stale.Claim(Now.AddMinutes(-1));
        var last = Job(exhausted);
        for (var i = IntegrationJob.MaxAttempts; i > 0; i--)
        {
            last.Claim(Now.AddMinutes(1 - 2 * i));
            if (i > 1) Assert.True(last.RecoverExpiredLease(last.LeaseUntil!.Value));
        }
        var live = Job(later);
        live.Claim(Now);
        var future = IntegrationJob.Schedule(later, new(Guid.NewGuid()), "future", Now.AddTicks(1));
        var cancelled = Job(terminal);
        cancelled.Cancel(Now);
        var failed = Job(terminal);
        failed.Claim(Now);
        failed.Fail(failed.LeaseToken!.Value, Now, JobFailure.Permanent);
        var done = Job(terminal);
        done.Claim(Now);
        var receipt = done.Complete(done.LeaseToken!.Value, Now);

        var jobs = new[] { done, failed, cancelled, future, live, last, stale, human, Job(busy), Job(busy), Job(busy) };
        foreach (var group in jobs.GroupBy(j => j.TenantId))
        {
            await using var db = fixture.IntegrationsContext(group.Key);
            db.Jobs.AddRange(group);
            if (group.Key == terminal) db.JobReceipts.Add(receipt);
            await db.SaveChangesAsync();
        }

        await using var ops = fixture.OperationsContext();
        var evidence = (await ops.Audit.CountAsync(), await ops.Outbox.CountAsync());
        var projection = new Projection();
        await using var reader = new IntegrationsDbContext(Options.AddInterceptors(projection).Options, new Scope(null));
        var first = await reader.ReadDueJobTenantsAsync(clock, Guid.Empty, 2);
        Assert.Equal(new[] { busy, user }, first);
        var second = await reader.ReadDueJobTenantsAsync(clock, first[^1], 2);
        Assert.Equal(new[] { expired, exhausted }, second);
        Assert.Empty(await reader.ReadDueJobTenantsAsync(clock, second[^1], 2));
        Assert.Equal(first, await reader.ReadDueJobTenantsAsync(clock, Guid.Empty, 2));
        Assert.Equal(new[] { busy }, await reader.ReadDueJobTenantsAsync(new Clock(Now.AddTicks(-10)), Guid.Empty, 64));
        Assert.Equal(5, projection.Reads);
        Assert.Empty(reader.ChangeTracker.Entries());
        Assert.Equal(evidence, (await ops.Audit.CountAsync(), await ops.Outbox.CountAsync()));

        await using var scoped = fixture.IntegrationsContext(expired);
        var unchanged = await scoped.Jobs.AsNoTracking().SingleAsync();
        Assert.Equal(stale.LeaseToken, unchanged.LeaseToken);
        Assert.Equal(1, unchanged.Attempts);

        // A page is only a hint. Cancellation, lease replacement and exhaustion use fresh tenant scopes.
        Assert.Equal(JobState.Cancelled, await new IntegrationJobCancellation(Options.Options, new Scope(user), clock)
            .CancelAsync(human.Id));
        Task<JobLease?> Claim(Guid tenant) => new IntegrationJobClaimer(Options.Options, new Scope(tenant), clock).ClaimAsync();
        Assert.Null(await Claim(first[1]));
        Assert.Null(await Claim(second[0]));
        var retry = Now.AddSeconds(5);
        Assert.DoesNotContain(expired, await reader.ReadDueJobTenantsAsync(new Clock(retry.AddTicks(-1)), Guid.Empty, 64));
        Assert.Contains(expired, await reader.ReadDueJobTenantsAsync(new Clock(retry), Guid.Empty, 64));
        var replacement = Assert.IsType<JobLease>(await new IntegrationJobClaimer(Options.Options,
            new Scope(expired), new Clock(retry)).ClaimAsync());
        Assert.Equal(stale.Id, replacement.JobId);
        Assert.NotEqual(stale.LeaseToken, replacement.Token);
        var renewal = new IntegrationJobLeaseRenewal(Options.Options, new Scope(expired),
            new Clock(replacement.Until.AddTicks(-1)));
        var extended = replacement.Until.AddMinutes(1);
        Assert.Equal(extended, await renewal.TryRenewAsync(replacement.JobId, replacement.Token));
        Assert.DoesNotContain(expired, await reader.ReadDueJobTenantsAsync(new Clock(replacement.Until), Guid.Empty, 64));
        Assert.Contains(expired, await reader.ReadDueJobTenantsAsync(new Clock(extended), Guid.Empty, 64));
        Assert.Null(await Claim(second[1]));
        await using var closed = fixture.IntegrationsContext(exhausted);
        Assert.Equal(JobFailure.LeaseExpired, (await closed.Jobs.SingleAsync()).Failure);
        Assert.Equal(new[] { busy }, await reader.ReadDueJobTenantsAsync(clock, Guid.Empty, 64));
    }
}
