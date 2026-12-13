using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using OpenNexus.Modules.Integrations.Domain;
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
        const string previous = "20261213131551_IntegrationJobs";
        await migrator.MigrateAsync(previous);
        var now = DateTimeOffset.UnixEpoch;
        var job = IntegrationJob.Schedule(tenant, new(Guid.NewGuid()), "existing", now);
        job.Claim(now);
        var token = job.LeaseToken!.Value;
        db.Jobs.Add(job);
        db.Subscriptions.Add(WebhookSubscription.Create(tenant, Guid.NewGuid(), "existing", "https://example.org/hook",
            ["customers.customer"], "issuer", "subject", "fixture", now, ["customers.customer"]));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        async Task<string> Snapshot() => await db.Database.SqlQueryRaw<string>("""
            SELECT md5((SELECT jsonb_agg(to_jsonb(j) ORDER BY "Id")::text FROM integrations.jobs j)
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
        var failure = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previous));
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        await using var read = fixture.IntegrationsContext(tenant);
        Assert.Equal(JobState.Succeeded, (await read.Jobs.SingleAsync()).State);
        Assert.Equal(job.Id, (await read.JobReceipts.SingleAsync()).JobId);
    }
}
