using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Domain;
using OpenNexus.Platform.Persistence.Operations;
using OpenNexusApi.Tests.Infrastructure;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class IntegrationJobTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private sealed record Scope(Guid? TenantId) : ITenantContext;
    private sealed class Clock(DateTimeOffset instant) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => instant;
    }

    private static readonly DateTimeOffset Due = DateTimeOffset.UnixEpoch.AddYears(60);
    private readonly ProbeJob payload = new(Guid.NewGuid());

    private Task<JobLease?> Claim(Guid? tenant, DateTimeOffset now) =>
        new IntegrationJobClaimer(new DbContextOptionsBuilder<IntegrationsDbContext>()
            .UseNpgsql(fixture.ConnectionString).Options, new Scope(tenant), new Clock(now)).ClaimAsync();

    private async Task<Guid> Enqueue(Guid tenant)
    {
        await using var db = fixture.IntegrationsContext(tenant);
        return await new IntegrationJobQueue(db).EnqueueAsync(payload, "key", Due);
    }

    [Fact]
    public async Task AC01_commit_survives_new_scopes_and_rollback_removes_job_audit_and_outbox()
    {
        var tenant = Guid.NewGuid();
        using var seed = fixture.Client(tenant);
        Guid rolledBack, eventId;
        await using (var db = fixture.IntegrationsContext(tenant))
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            rolledBack = await new IntegrationJobQueue(db).EnqueueAsync(payload, "rollback", Due);
            eventId = await db.Set<AuditEntry>().Where(a => a.TenantId == tenant && a.EntityId == rolledBack)
                .Select(a => a.Id).SingleAsync();
            Assert.True(await db.Set<OutboxEvent>().AnyAsync(e => e.EventId == eventId));
            Assert.Null(await Claim(tenant, Due));
            await tx.RollbackAsync();
        }
        await using var operations = fixture.OperationsContext();
        Assert.False(await operations.Audit.AnyAsync(a => a.Id == eventId));
        Assert.False(await operations.Outbox.AnyAsync(e => e.EventId == eventId));
        Assert.Null(await Claim(tenant, Due));

        Guid committed;
        await using (var db = fixture.IntegrationsContext(tenant))
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            committed = await new IntegrationJobQueue(db).EnqueueAsync(payload, "key", Due);
            await tx.CommitAsync();
        }
        Assert.Null(await Claim(tenant, Due.AddMilliseconds(-1)));
        var lease = Assert.IsType<JobLease>(await Claim(tenant, Due));
        Assert.Equal(committed, lease.JobId);
        Assert.Equal(payload, lease.Payload);
        await using var read = fixture.IntegrationsContext(tenant);
        var job = await read.Jobs.SingleAsync();
        Assert.Equal(JobState.Running, job.State);
        Assert.Equal(lease.Token, job.LeaseToken);
    }

    [Fact]
    public async Task AC02_concurrent_duplicates_preserve_original_job_and_another_tenant_is_independent()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        using var first = fixture.Client(a);
        using var second = fixture.Client(b);
        var ids = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Enqueue(a)));
        var id = Assert.Single(ids.Distinct());
        await using var db = fixture.IntegrationsContext(a);
        var queue = new IntegrationJobQueue(db);
        var conflict = await Assert.ThrowsAsync<DomainException>(() =>
            queue.EnqueueAsync(new(Guid.NewGuid()), "key", Due));
        Assert.Equal("job_key_conflict", conflict.Code);
        Assert.Equal(id, await queue.EnqueueAsync(payload, "key", Due.AddDays(-1)));
        var original = await db.Jobs.SingleAsync();
        Assert.Equal(payload.Reference, original.Reference);
        Assert.Equal(Due, original.AvailableAt);
        await using var operations = fixture.OperationsContext();
        Assert.Equal(1, await operations.Audit.CountAsync(e => e.TenantId == a && e.EntityId == id));
        Assert.Null(await Claim(b, Due));
        var other = await Enqueue(b);
        Assert.NotEqual(id, other);
        Assert.Equal(other, (await Claim(b, Due))?.JobId);
        Assert.Equal(id, (await Claim(a, Due))?.JobId);
    }

    [Fact]
    public async Task Concurrent_claims_grant_one_lease_and_expiry_fences_stale_writes()
    {
        var tenant = Guid.NewGuid();
        using var seed = fixture.Client(tenant);
        var id = await Enqueue(tenant);
        var claims = await Task.WhenAll(Claim(tenant, Due), Claim(tenant, Due));
        var lease = Assert.Single(claims.OfType<JobLease>());
        Assert.Equal(1, lease.Attempt);
        Assert.Equal(Due.AddMinutes(1), lease.Until);
        await using var stale = fixture.IntegrationsContext(tenant);
        var old = await stale.Jobs.SingleAsync();
        Assert.Null(await Claim(tenant, lease.Until.AddMilliseconds(-1)));
        var recovered = await Task.WhenAll(Claim(tenant, lease.Until), Claim(tenant, lease.Until));
        Assert.All(recovered, item => Assert.Null(item));
        var due = lease.Until.AddSeconds(5);
        Assert.Null(await Claim(tenant, due.AddTicks(-1)));
        await using var check = fixture.IntegrationsContext(tenant);
        var pending = await check.Jobs.SingleAsync();
        Assert.Equal(JobState.Pending, pending.State);
        Assert.Equal(JobFailure.LeaseExpired, pending.Failure);
        Assert.Equal(1, pending.Attempts);
        Assert.Equal(due, pending.AvailableAt);
        Assert.Null(pending.LeaseUntil);
        Assert.Null(pending.LeaseToken);
        Assert.Empty(await check.JobReceipts.ToArrayAsync());
        await using var ops = fixture.OperationsContext();
        var events = await ops.Audit.Where(a => a.TenantId == tenant && a.EntityId == id).Select(a => a.Id).ToArrayAsync();
        Assert.Equal(3, events.Length);
        Assert.Equal(3, await ops.Outbox.CountAsync(o => events.Contains(o.EventId)));
        var retries = await Task.WhenAll(Claim(tenant, due), Claim(tenant, due));
        var next = Assert.Single(retries.OfType<JobLease>());
        Assert.Equal(id, next.JobId);
        Assert.NotEqual(lease.Token, next.Token);
        Assert.Equal(2, next.Attempt);
        Assert.True(old.RecoverExpiredLease(lease.Until));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        await using var read = fixture.IntegrationsContext(tenant);
        Assert.Equal(next.Token, (await read.Jobs.SingleAsync()).LeaseToken);
    }

    [Fact]
    public async Task Database_rejects_unknown_tenants_and_duplicate_keys_even_outside_queue()
    {
        var tenant = Guid.NewGuid();
        await using (var missing = fixture.IntegrationsContext(tenant))
        {
            var error = await Assert.ThrowsAsync<DbUpdateException>(() =>
                new IntegrationJobQueue(missing).EnqueueAsync(payload, "key", Due));
            Assert.Equal("FK_jobs_tenant", Assert.IsType<Npgsql.PostgresException>(error.InnerException).ConstraintName);
        }
        using var seed = fixture.Client(tenant);
        await Enqueue(tenant);
        await using var db = fixture.IntegrationsContext(tenant);
        db.Jobs.Add(IntegrationJob.Schedule(tenant, payload, "key", Due));
        var duplicate = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("IX_jobs_TenantId_Kind_IdempotencyKey",
            Assert.IsType<Npgsql.PostgresException>(duplicate.InnerException).ConstraintName);
    }

    [Fact]
    public async Task Missing_tenant_and_foreign_detached_writes_are_rejected()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        using var seed = fixture.Client(a);
        using var other = fixture.Client(b);
        var id = await Enqueue(a);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Claim(null, Due));
        await using var db = fixture.IntegrationsContext(b);
        Assert.Empty(await db.Jobs.ToArrayAsync());
        var forged = IntegrationJob.Schedule(b, payload, "forged", Due);
        db.Entry(forged).Property(j => j.Id).CurrentValue = id;
        db.Attach(forged);
        forged.Claim(Due);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        Assert.Equal(1, (await Claim(a, Due))?.Attempt);
    }
}
