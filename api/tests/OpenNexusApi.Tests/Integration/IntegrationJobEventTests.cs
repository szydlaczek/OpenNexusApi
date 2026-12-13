using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class WebhookTests
{
    [Fact]
    public async Task AC07_job_and_receipt_events_reach_operations_without_webhook_fanout()
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, Admin);
        var subscription = await Issue(admin);
        var reference = Guid.NewGuid();
        var key = $"probe-key-{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<IntegrationsDbContext>().UseNpgsql(fixture.ConnectionString).Options;
        var scope = new WebhookTenantScope(tenant);
        await using var db = fixture.IntegrationsContext(tenant);
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS user_probe_effects (tenant_id uuid NOT NULL)");
        var id = await new IntegrationJobQueue(db).EnqueueAsync(new ProbeJob(reference), key, DateTimeOffset.UnixEpoch);
        var lease = Assert.IsType<JobLease>(await new IntegrationJobClaimer(options, scope, fixture.Clock).ClaimAsync());
        var runner = new ProbeJobCompletion(options, scope, fixture.Clock, new IntegrationJobAccessTests.Effect());
        Assert.True(await runner.TryCompleteAsync(id, lease.Token));
        var receipt = await db.JobReceipts.SingleAsync();
        Assert.Equal(id, receipt.JobId);

        await using var ops = fixture.OperationsContext();
        var audit = await ops.Audit.Where(a => a.TenantId == tenant && (a.EntityId == id || a.EntityId == receipt.Id))
            .ToArrayAsync();
        Assert.Equal(3, audit.Count(a => a.EntityType == "integrations.integrationjob"));
        Assert.Single(audit, a => a.EntityType == "integrations.jobreceipt" && a.Operation == "Created");
        var ids = audit.Select(a => a.Id).ToArray();
        var sources = await ops.Outbox.Where(o => ids.Contains(o.EventId)).ToArrayAsync();
        Assert.Equal(4, sources.Length);
        var metadata = JsonSerializer.Serialize(new { audit, sources, receipt });
        Assert.DoesNotContain(key, metadata);
        Assert.DoesNotContain(reference.ToString(), metadata);
        Assert.DoesNotContain(lease.Token.ToString(), metadata);

        foreach (var eventId in ids) await Receive(eventId);
        Assert.Equal(4, await ops.Receipts.CountAsync(r => ids.Contains(r.EventId)));
        Assert.Empty(await db.Receipts.ToArrayAsync());
        Assert.Empty(await db.Deliveries.ToArrayAsync());

        // The same active subscription and canonical subscriber still accept eligible customer events.
        var customer = await Event(admin, tenant);
        await Receive(customer);
        Assert.Equal(customer, (await Delivery(admin, subscription.Subscription.Id)).EventId);
        Assert.Equal(customer, (await db.Receipts.SingleAsync()).EventId);
    }
}
