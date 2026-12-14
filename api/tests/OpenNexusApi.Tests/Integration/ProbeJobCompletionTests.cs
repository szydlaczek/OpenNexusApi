using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class IntegrationJobTests
{
    // No uniqueness constraint here: a second application would be visible.
    private sealed class ProbeEffect(Guid expectedReference, Action? afterInsert = null) : ILocalProbeEffect
    {
        public async Task ApplyAsync(IntegrationsDbContext db, Guid tenantId, ProbeJob payload, CancellationToken ct)
        {
            Assert.Equal(expectedReference, payload.Reference);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO probe_effects (tenant_id) VALUES ({tenantId})", ct);
            afterInsert?.Invoke();
        }
    }

    private async Task<JobLease> StartProbe(Guid tenant)
    {
        using var seed = fixture.Client(tenant);
        await using var db = fixture.IntegrationsContext(tenant);
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS probe_effects (tenant_id uuid NOT NULL)");
        await Enqueue(tenant);
        return Assert.IsType<JobLease>(await Claim(tenant, Due));
    }

    private Task<bool> Complete(Guid tenant, JobLease lease, TimeProvider clock, Action? afterInsert = null) =>
        new ProbeJobCompletion(new DbContextOptionsBuilder<IntegrationsDbContext>()
            .UseNpgsql(fixture.ConnectionString).Options, new Scope(tenant), clock,
            new ProbeEffect(payload.Reference, afterInsert)).TryCompleteAsync(lease.JobId, lease.Token);

    private static Task<int> EffectCount(IntegrationsDbContext db, Guid tenant) =>
        db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM probe_effects WHERE tenant_id = {tenant}")
            .SingleAsync();

    [Fact]
    public async Task AC03_only_the_current_tenant_and_lease_can_commit_once()
    {
        var tenant = Guid.NewGuid();
        var other = Guid.NewGuid();
        using var foreignSeed = fixture.Client(other);
        var first = await StartProbe(tenant);
        Assert.False(await Complete(other, first, new Clock(Due)));
        Assert.False(await Complete(tenant, first, new Clock(first.Until)));
        Assert.Null(await Claim(other, first.Until));
        Assert.Null(await Claim(tenant, first.Until));
        Assert.False(await Complete(tenant, first, new Clock(first.Until.AddSeconds(1))));
        var clock = new Clock(first.Until.AddSeconds(5));
        var replacement = Assert.IsType<JobLease>(await Claim(tenant, clock.GetUtcNow()));
        Assert.False(await Complete(tenant, first, clock));
        var results = await Task.WhenAll(Complete(tenant, replacement, clock), Complete(tenant, replacement, clock));
        Assert.Single(results, success => success);
        Assert.False(await Complete(tenant, replacement, clock));
        Assert.Null(await Claim(tenant, replacement.Until));

        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Null(job.LeaseToken);
        Assert.Null(job.LeaseUntil);
        Assert.Equal(first.JobId, (await db.JobReceipts.SingleAsync()).JobId);
        Assert.Equal(1, await EffectCount(db, tenant));
        await using var foreign = fixture.IntegrationsContext(other);
        Assert.Empty(await foreign.JobReceipts.ToArrayAsync());
        Assert.Equal(0, await EffectCount(foreign, other));
    }

    [Fact]
    public async Task Receipt_constraints_reject_duplicates_and_foreign_job_ids()
    {
        var tenant = Guid.NewGuid();
        var other = Guid.NewGuid();
        using var seed = fixture.Client(other);
        var lease = await StartProbe(tenant);
        Assert.True(await Complete(tenant, lease, new Clock(Due)));

        async Task<string?> InsertReceipt(Guid scope)
        {
            await using var db = fixture.IntegrationsContext(scope);
            var forged = IntegrationJob.Schedule(scope, payload, "forged", Due);
            db.Entry(forged).Property(j => j.Id).CurrentValue = lease.JobId;
            forged.Claim(Due);
            db.JobReceipts.Add(forged.Complete(forged.LeaseToken!.Value, Due));
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            return Assert.IsType<Npgsql.PostgresException>(error.InnerException).ConstraintName;
        }

        Assert.Equal("IX_job_receipts_TenantId_JobId", await InsertReceipt(tenant));
        Assert.Equal("FK_job_receipts_jobs_TenantId_JobId", await InsertReceipt(other));
        await using var read = fixture.IntegrationsContext(tenant);
        var receipt = await read.JobReceipts.AsNoTracking().SingleAsync();
        await using var foreign = fixture.IntegrationsContext(other);
        foreign.Entry(receipt).Property(r => r.TenantId).CurrentValue = other;
        foreign.JobReceipts.Remove(receipt);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => foreign.SaveChangesAsync());
        Assert.Equal(receipt.Id, (await read.JobReceipts.SingleAsync()).Id);
    }

    private sealed class AdjustableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = Due;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task AC03_crash_and_expiry_before_commit_leave_no_effect_receipt_or_finalization()
    {
        var tenant = Guid.NewGuid();
        var lease = await StartProbe(tenant);
        var clock = new AdjustableClock();
        await Assert.ThrowsAsync<IOException>(() => Complete(tenant, lease, clock, () => throw new IOException()));
        Assert.False(await Complete(tenant, lease, clock, () => clock.Now = lease.Until));

        await using var db = fixture.IntegrationsContext(tenant);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(JobState.Running, job.State);
        Assert.Equal(lease.Token, job.LeaseToken);
        Assert.Empty(await db.JobReceipts.ToArrayAsync());
        Assert.Equal(0, await EffectCount(db, tenant));
        await using var operations = fixture.OperationsContext();
        Assert.Equal(2, await operations.Audit.CountAsync(a => a.TenantId == tenant && a.EntityId == job.Id));
        Assert.False(await operations.Audit.AnyAsync(a => a.TenantId == tenant && a.EntityType == "integrations.jobreceipt"));

        Assert.Null(await Claim(tenant, lease.Until));
        clock.Now = lease.Until.AddSeconds(5);
        var replacement = Assert.IsType<JobLease>(await Claim(tenant, clock.Now));
        Assert.True(await Complete(tenant, replacement, clock));
        Assert.Equal(1, await EffectCount(db, tenant));
        Assert.Equal(job.Id, (await db.JobReceipts.SingleAsync()).JobId);
    }
}
