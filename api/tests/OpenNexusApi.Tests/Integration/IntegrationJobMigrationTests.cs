using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexusApi.Tests.Infrastructure;

namespace OpenNexusApi.Tests.Integration;

// An independent fixture keeps schema transitions away from completion tests.
public sealed class IntegrationJobMigrationTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Up_down_up_preserves_existing_jobs_and_subscriptions_and_down_refuses_completed_work()
    {
        var tenant = Guid.NewGuid();
        using var seed = fixture.Client(tenant);
        await using var db = fixture.IntegrationsContext(tenant);
        var migrator = db.GetService<IMigrator>();
        const string bounded = "20261213205255_BoundedJobAttempts";
        const string previous = "20261213131551_IntegrationJobs";
        const string completion = "20261213200055_JobCompletion";
        var now = DateTimeOffset.UnixEpoch;
        var job = IntegrationJob.Schedule(tenant, new(Guid.NewGuid()), "existing", now);
        job.Claim(now);
        var token = job.LeaseToken!.Value;
        db.Jobs.Add(job);
        db.Subscriptions.Add(WebhookSubscription.Create(tenant, Guid.NewGuid(), "existing", "https://example.org/hook",
            ["customers.customer"], "issuer", "subject", "fixture", now, ["customers.customer"]));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await migrator.MigrateAsync(previous);

        async Task<string> Snapshot() => await db.Database.SqlQueryRaw<string>("""
            SELECT md5((SELECT jsonb_agg(to_jsonb(j) - 'ActorIssuer' - 'ActorSubject' - 'Failure' - 'CancellationRequestedAt' ORDER BY "Id")::text FROM integrations.jobs j)
                    || (SELECT jsonb_agg(to_jsonb(s) ORDER BY "Id")::text FROM integrations.subscriptions s)) AS "Value"
            """).SingleAsync();

        var before = await Snapshot();
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Snapshot());
        Assert.Empty(await db.JobReceipts.ToArrayAsync());
        await migrator.MigrateAsync(previous);
        Assert.Equal(before, await Snapshot());
        Assert.True(await db.Database.SqlQueryRaw<bool>(
            """SELECT to_regclass('integrations.job_receipts') IS NULL AS "Value" """).SingleAsync());
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Snapshot());

        var running = await db.Jobs.SingleAsync();
        db.JobReceipts.Add(running.Complete(token, now));
        await db.SaveChangesAsync();
        var completed = await Snapshot();
        await migrator.MigrateAsync(completion);
        Assert.Equal(completed, await Snapshot());
        await db.Database.MigrateAsync();
        Assert.Equal(completed, await Snapshot());
        var failure = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previous));
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        await db.Database.MigrateAsync();
        await using var read = fixture.IntegrationsContext(tenant);
        Assert.Equal(JobState.Succeeded, (await read.Jobs.SingleAsync()).State);
        Assert.Equal(job.Id, (await read.JobReceipts.SingleAsync()).JobId);

        foreach (var reason in new[] { JobFailure.Transient, JobFailure.Permanent })
        {
            var failed = IntegrationJob.Schedule(tenant, new(Guid.NewGuid()), "rollback", now);
            failed.Claim(now);
            failed.Fail(failed.LeaseToken!.Value, now, reason);
            read.Jobs.Add(failed);
            await read.SaveChangesAsync();
            var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(completion));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            await db.Database.MigrateAsync();
            Assert.Equal(reason, (await read.Jobs.AsNoTracking().SingleAsync(j => j.Id == failed.Id)).Failure);
            var prior = await Snapshot();
            await migrator.MigrateAsync(bounded);
            Assert.Equal(prior, await Snapshot());
            await db.Database.MigrateAsync();
            Assert.Equal(reason, (await read.Jobs.AsNoTracking().SingleAsync(j => j.Id == failed.Id)).Failure);
            read.Jobs.Remove(failed);
            await read.SaveChangesAsync();
        }

        var cancelled = IntegrationJob.Schedule(tenant, new(Guid.NewGuid()), "cancelled", now);
        cancelled.Cancel(now);
        read.Jobs.Add(cancelled);
        await read.SaveChangesAsync();
        var blocked = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(bounded));
        Assert.Equal(PostgresErrorCodes.CheckViolation, blocked.SqlState);
        await db.Database.MigrateAsync();
        var preserved = await read.Jobs.AsNoTracking().SingleAsync(j => j.Id == cancelled.Id);
        Assert.Equal(JobState.Cancelled, preserved.State);
        Assert.Equal(now, preserved.CancellationRequestedAt);
        Assert.Equal(job.Id, (await read.JobReceipts.AsNoTracking().SingleAsync()).JobId);

        const string cancellation = "20261213210138_JobCancellation";
        var legacy = await Snapshot();
        await migrator.MigrateAsync(cancellation);
        Assert.Equal(legacy, await Snapshot());
        await db.Database.MigrateAsync();
        Assert.Equal(legacy, await Snapshot());
        Assert.All(await read.Jobs.AsNoTracking().ToListAsync(), j =>
        {
            Assert.Equal(IntegrationJob.ProbeKind, j.Kind);
            Assert.Null(j.ActorIssuer);
            Assert.Null(j.ActorSubject);
        });

        var userJob = IntegrationJob.ScheduleUserProbe(tenant, new(Guid.NewGuid()), "issuer", "subject", now);
        read.Jobs.Add(userJob);
        await read.SaveChangesAsync();
        var refusal = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(cancellation));
        Assert.Equal("CK_jobs_technical_only", refusal.ConstraintName);
        var attributed = await read.Jobs.AsNoTracking().SingleAsync(j => j.Id == userJob.Id);
        Assert.Equal("issuer", attributed.ActorIssuer);
        Assert.Equal("subject", attributed.ActorSubject);

        const string actor = "20261213211139_UserProbeActor";
        await db.Database.MigrateAsync();
        var existing = await Snapshot();
        await migrator.MigrateAsync(actor);
        Assert.Equal(existing, await Snapshot());
        await db.Database.MigrateAsync();
        Assert.Equal(existing, await Snapshot());
        Assert.Equal("subject", (await read.Jobs.AsNoTracking().SingleAsync(j => j.Id == userJob.Id)).ActorSubject);

        // EF commits each downgrade separately. Exercise the backoff guard at its own schema version.
        const string backoff = "20261214064753_AbandonedLeaseBackoff";
        await migrator.MigrateAsync(backoff);
        userJob.Claim(now);
        Assert.True(userJob.RecoverExpiredLease(now.AddMinutes(1)));
        await read.SaveChangesAsync();
        var delayed = await Snapshot();
        var incompatible = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(actor));
        Assert.Equal(PostgresErrorCodes.CheckViolation, incompatible.SqlState);
        Assert.Equal("CK_jobs_lease", incompatible.ConstraintName);
        Assert.Equal(backoff, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(delayed, await Snapshot());
        var retry = await read.Jobs.AsNoTracking().SingleAsync(j => j.Id == userJob.Id);
        Assert.Equal(JobFailure.LeaseExpired, retry.Failure);
        Assert.Equal(now.AddSeconds(65), retry.AvailableAt);
        Assert.Equal(job.Id, (await read.JobReceipts.AsNoTracking().SingleAsync()).JobId);

        await db.Database.MigrateAsync();
        Assert.Equal(delayed, await Snapshot());
        await using var routing = new IntegrationsDbContext(new DbContextOptionsBuilder<IntegrationsDbContext>()
            .UseNpgsql(fixture.ConnectionString).Options, new WebhookTenantScope(null));
        Assert.Equal((Guid.Empty, 0L), await routing.ReadCheckpointAsync(default));
        Assert.True(await routing.TryAdvanceCheckpointAsync(0, tenant, default));
        var midPass = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(backoff));
        Assert.Equal("CK_job_checkpoint_at_start", midPass.ConstraintName);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal((tenant, 1L), await routing.ReadCheckpointAsync(default));
        Assert.True(await routing.TryAdvanceCheckpointAsync(1, Guid.Empty, default));
        await migrator.MigrateAsync(backoff);
        Assert.Equal(delayed, await Snapshot());
        Assert.True(await db.Database.SqlQueryRaw<bool>(
            """SELECT to_regclass('integrations.job_checkpoint') IS NULL AS "Value" """).SingleAsync());
        await db.Database.MigrateAsync();
        Assert.Equal((Guid.Empty, 0L), await routing.ReadCheckpointAsync(default));
        Assert.Equal(delayed, await Snapshot());
        var retained = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == userJob.Id);
        Assert.Equal(JobFailure.LeaseExpired, retained.Failure);
        Assert.Equal("subject", retained.ActorSubject);
        Assert.Equal(job.Id, (await db.JobReceipts.AsNoTracking().SingleAsync()).JobId);
    }
}
