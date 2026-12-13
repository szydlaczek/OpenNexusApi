using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Integrations.Services;

public sealed class WebhookDeliveryProcessor(DbContextOptions<IntegrationsDbContext> options, WebhookCatalog catalog,
    IMembershipAccessReader access, WebhookSecrets secrets, IWebhookTransport transport, TimeProvider time)
{
    public async Task<bool> DispatchOneAsync(CancellationToken ct)
    {
        // Only infrastructure enumerates due trusted persisted jobs across tenants. Each mutation
        // below uses a new immutable tenant context and both ID/tenant predicates under row locks.
        await using var scan = new IntegrationsDbContext(options, new WebhookTenantScope(null));
        var now = time.GetUtcNow();
        var candidates = await scan.Deliveries.IgnoreQueryFilters().AsNoTracking().Where(d => d.State == "Pending" && d.AvailableAt <= now)
            .OrderBy(d => d.AvailableAt).ThenBy(d => d.Id).Take(20)
            .Select(d => new { d.Id, d.TenantId }).ToArrayAsync(ct);
        foreach (var candidate in candidates)
        {
            await using var db = new IntegrationsDbContext(options, new WebhookTenantScope(candidate.TenantId));
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var delivery = await db.Deliveries.FromSqlInterpolated($"""
                SELECT * FROM integrations.deliveries WHERE "Id"={candidate.Id} AND "TenantId"={candidate.TenantId}
                AND "State"='Pending' AND "AvailableAt"<={now} FOR UPDATE SKIP LOCKED
                """).SingleOrDefaultAsync(ct);
            if (delivery is null) continue;
            var subscription = await db.Subscriptions.FromSqlInterpolated($"""
                SELECT * FROM integrations.subscriptions WHERE "Id"={delivery.SubscriptionId} AND "TenantId"={candidate.TenantId} FOR UPDATE
                """).SingleAsync(ct);
            string? suspended = !subscription.IsActive ? "SubscriptionDisabled" :
                !subscription.EntityTypes.Contains(delivery.EntityType) ? "FilterChanged" : null;
            var permission = catalog.ReadPermission(delivery.EntityType);
            if (suspended is null)
            {
                var current = await access.ReadAsync(new(subscription.SponsorIssuer, subscription.SponsorSubject), candidate.TenantId, ct);
                if (!current.IsActive || permission is null || !current.Permissions.Contains(permission)) suspended = "AccessRevoked";
            }
            if (suspended is not null) delivery.Suspend(suspended);
            else
            {
                WebhookHttpResult result;
                try
                {
                    var secret = secrets.Unprotect(candidate.TenantId, subscription.Id, subscription.ProtectedSecret);
                    var timestamp = time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                    var packet = new WebhookPacket(subscription.Url, delivery.Payload, delivery.EventId, delivery.Id, timestamp,
                        WebhookSecrets.Sign(secret, timestamp, delivery.Payload));
                    result = await transport.SendAsync(packet, ct);
                }
                catch (CryptographicException) { result = new(null, "SigningKeyUnavailable"); }
                var attempt = delivery.Complete(time.GetUtcNow(), result.Status, result.Error);
                db.Attempts.Add(attempt);
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        }
        return false;
    }
}
