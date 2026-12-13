using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Platform.Core.Events;

namespace OpenNexus.Modules.Integrations.Services;

public sealed class WebhookEventSubscriber(DbContextOptions<IntegrationsDbContext> options, WebhookCatalog catalog, TimeProvider time)
    : IRecordedChangeSubscriber
{
    public async Task ReceiveAsync(RecordedChangeDetails change, CancellationToken ct)
    {
        if (change.TenantId is not { } tenant || catalog.ReadPermission(change.EntityType) is null ||
            change.Operation is not ("Created" or "Updated" or "Deleted")) return;
        await using var db = new IntegrationsDbContext(options, new WebhookTenantScope(tenant));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // The fixed subscriber namespace + stable source ID serializes duplicate fanout.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({'W' + change.EventId.ToString("N")}, 0))", ct);
        if (await db.Receipts.AnyAsync(r => r.EventId == change.EventId, ct)) return;
        var subscriptions = await db.Subscriptions.AsNoTracking().Where(s => s.IsActive && s.StartsAt <= change.OccurredAt).ToArrayAsync(ct);
        var payload = JsonSerializer.Serialize(new { schemaVersion = 1, eventId = change.EventId, tenantId = tenant,
            entityType = change.EntityType, entityId = change.EntityId, operation = change.Operation, occurredAt = change.OccurredAt });
        foreach (var sub in subscriptions.Where(s => s.EntityTypes.Contains(change.EntityType)))
            db.Deliveries.Add(WebhookDelivery.Create(tenant, sub.Id, change.EventId, change.EntityType, payload, time.GetUtcNow()));
        db.Receipts.Add(new WebhookReceipt(change.EventId, tenant, time.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
