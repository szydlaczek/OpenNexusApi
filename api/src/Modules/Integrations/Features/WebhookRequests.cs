using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Integrations.Contracts;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Permissions;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Integrations.Features;

public sealed record ListWebhooksQuery(int Page = 1, int PageSize = 20) : HumanPermissionRequest<PagedResult<WebhookResponse>>(WebhookPermissions.Read), IPagedRequest;
public sealed record GetWebhookQuery(Guid Id) : HumanPermissionRequest<WebhookResponse?>(WebhookPermissions.Read);
public sealed record GetWebhookEventTypesQuery() : HumanPermissionRequest<IReadOnlyList<WebhookEventTypeResponse>>(WebhookPermissions.Read);
public sealed record CreateWebhookCommand(CreateWebhookInput Input) : HumanPermissionRequest<IssuedWebhookResponse>(WebhookPermissions.Manage), IHasInput<CreateWebhookInput>;
public sealed record UpdateWebhookCommand(Guid Id, UpdateWebhookInput Input) : HumanPermissionRequest<WebhookResponse?>(WebhookPermissions.Manage), IHasInput<UpdateWebhookInput>;
public sealed record RotateWebhookCommand(Guid Id, WebhookVersionInput Input) : HumanPermissionRequest<IssuedWebhookResponse?>(WebhookPermissions.Manage), IHasInput<WebhookVersionInput>;
public sealed record ListWebhookDeliveriesQuery(int Page = 1, int PageSize = 20, Guid? SubscriptionId = null, string? State = null)
    : HumanPermissionRequest<PagedResult<WebhookDeliveryResponse>>(WebhookPermissions.Read), IPagedRequest;
public sealed record GetWebhookDeliveryQuery(Guid Id) : HumanPermissionRequest<WebhookDeliveryDetail?>(WebhookPermissions.Read);
public sealed record RetryWebhookDeliveryCommand(Guid Id, WebhookVersionInput Input)
    : HumanPermissionRequest<WebhookDeliveryResponse?>(WebhookPermissions.Manage), IHasInput<WebhookVersionInput>;

public sealed class ListWebhooksHandler(IntegrationsDbContext db)
{
    public async Task<PagedResult<WebhookResponse>> Handle(ListWebhooksQuery q, CancellationToken ct)
    {
        var count = await db.Subscriptions.CountAsync(ct);
        var rows = await db.Subscriptions.AsNoTracking().OrderBy(s => s.Name).ThenBy(s => s.Id)
            .Skip((q.Page - 1) * q.PageSize).Take(q.PageSize).ToArrayAsync(ct);
        return new(rows.Select(WebhookResponse.From).ToArray(), q.Page, q.PageSize, count);
    }
}
public sealed class GetWebhookHandler(IntegrationsDbContext db)
{
    public async Task<WebhookResponse?> Handle(GetWebhookQuery q, CancellationToken ct) =>
        await db.Subscriptions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == q.Id, ct) is { } sub ? WebhookResponse.From(sub) : null;
}
public sealed class GetWebhookEventTypesHandler(WebhookCatalog catalog, IMembershipAccessReader access, WebhookAuthorization actor, ITenantContext tenant)
{
    public async Task<IReadOnlyList<WebhookEventTypeResponse>> Handle(GetWebhookEventTypesQuery q, CancellationToken ct)
    {
        var current = await access.ReadAsync(actor.Identity, tenant.RequiredTenantId, ct);
        return catalog.Entities.Where(e => current.Permissions.Contains(e.ReadPermission))
            .Select(e => new WebhookEventTypeResponse(e.EntityType, ["Created", "Updated", "Deleted"])).ToArray();
    }
}
public sealed class CreateWebhookHandler(IntegrationsDbContext db, ITenantContext tenant, WebhookAuthorization actor, WebhookSecrets secrets, WebhookCatalog catalog)
{
    public async Task<IssuedWebhookResponse> Handle(CreateWebhookCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var tenantId = tenant.RequiredTenantId;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"webhooks:" + tenantId.ToString("N")}, 0))", ct);
        await actor.EnsureManageAsync(request.Input.EntityTypes, ct);
        if (await db.Subscriptions.CountAsync(ct) >= 100) throw new OpenNexus.Platform.Domain.DomainException("webhook_limit", "At most 100 subscriptions per tenant.");
        var id = Guid.NewGuid(); var secret = secrets.Generate(); var identity = actor.Identity;
        // Match the canonical audit event clock; injected time controls delivery scheduling.
        var sub = WebhookSubscription.Create(tenantId, id, request.Input.Name, request.Input.Url, request.Input.EntityTypes,
            identity.Issuer, identity.Subject, secrets.Protect(tenantId, id, secret), DateTimeOffset.UtcNow, catalog.Types);
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return new(WebhookResponse.From(sub), secret);
    }
}
public sealed class UpdateWebhookHandler(IntegrationsDbContext db, WebhookAuthorization actor, WebhookCatalog catalog, ITenantContext tenant)
{
    public async Task<WebhookResponse?> Handle(UpdateWebhookCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var sub = await db.Subscriptions.FromSqlInterpolated($"""
            SELECT * FROM integrations.subscriptions WHERE "Id"={request.Id} AND "TenantId"={tenant.RequiredTenantId} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (sub is null) return null;
        await actor.EnsureManageAsync(sub.EntityTypes.Concat(request.Input.EntityTypes), ct);
        sub.Update(request.Input.ExpectedVersion!.Value, request.Input.Name, request.Input.Url, request.Input.EntityTypes, request.Input.IsActive, catalog.Types);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return WebhookResponse.From(sub);
    }
}
public sealed class RotateWebhookHandler(IntegrationsDbContext db, WebhookAuthorization actor, WebhookSecrets secrets, ITenantContext tenant)
{
    public async Task<IssuedWebhookResponse?> Handle(RotateWebhookCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var sub = await db.Subscriptions.FromSqlInterpolated($"""
            SELECT * FROM integrations.subscriptions WHERE "Id"={request.Id} AND "TenantId"={tenant.RequiredTenantId} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (sub is null) return null;
        await actor.EnsureManageAsync(sub.EntityTypes, ct);
        var secret = secrets.Generate();
        sub.Rotate(request.Input.ExpectedVersion!.Value, secrets.Protect(sub.TenantId, sub.Id, secret));
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return new(WebhookResponse.From(sub), secret);
    }
}
public sealed class ListWebhookDeliveriesHandler(IntegrationsDbContext db)
{
    public async Task<PagedResult<WebhookDeliveryResponse>> Handle(ListWebhookDeliveriesQuery q, CancellationToken ct)
    {
        var query = db.Deliveries.AsNoTracking().Where(d => (q.SubscriptionId == null || d.SubscriptionId == q.SubscriptionId) && (q.State == null || d.State == q.State));
        var count = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(d => d.CreatedAt).ThenBy(d => d.Id).Skip((q.Page - 1) * q.PageSize).Take(q.PageSize).ToArrayAsync(ct);
        return new(rows.Select(WebhookDeliveryResponse.From).ToArray(), q.Page, q.PageSize, count);
    }
}
public sealed class GetWebhookDeliveryHandler(IntegrationsDbContext db)
{
    public async Task<WebhookDeliveryDetail?> Handle(GetWebhookDeliveryQuery q, CancellationToken ct)
    {
        var delivery = await db.Deliveries.AsNoTracking().SingleOrDefaultAsync(d => d.Id == q.Id, ct);
        if (delivery is null) return null;
        var attempts = await db.Attempts.AsNoTracking().Where(a => a.DeliveryId == q.Id).OrderBy(a => a.Number)
            .Select(a => new WebhookAttemptResponse(a.Number, a.AttemptedAt, a.HttpStatus, a.Error)).ToArrayAsync(ct);
        return new(WebhookDeliveryResponse.From(delivery), attempts);
    }
}
public sealed class RetryWebhookDeliveryHandler(IntegrationsDbContext db, WebhookAuthorization actor, TimeProvider time, ITenantContext tenant)
{
    public async Task<WebhookDeliveryResponse?> Handle(RetryWebhookDeliveryCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Same lock order as dispatch: delivery first, subscription second.
        var delivery = await db.Deliveries.FromSqlInterpolated($"""
            SELECT * FROM integrations.deliveries WHERE "Id"={request.Id} AND "TenantId"={tenant.RequiredTenantId} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (delivery is null) return null;
        var sub = await db.Subscriptions.FromSqlInterpolated($"""
            SELECT * FROM integrations.subscriptions WHERE "Id"={delivery.SubscriptionId} AND "TenantId"={tenant.RequiredTenantId} FOR UPDATE
            """).SingleAsync(ct);
        await actor.EnsureManageAsync(sub.EntityTypes, ct);
        await actor.EnsureDispatchAsync(sub, delivery.EntityType, ct);
        delivery.Replay(request.Input.ExpectedVersion!.Value, time.GetUtcNow());
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return WebhookDeliveryResponse.From(delivery);
    }
}
