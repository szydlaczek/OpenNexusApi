using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Permissions;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;
namespace OpenNexus.Modules.Integrations.Services;

public sealed class WebhookAuthorization(IMembershipAccessReader reader, ICurrentUser user, ITenantContext tenant, WebhookCatalog catalog)
{
    public ExternalIdentity Identity => !ApiKeyPrincipal.IsMachine(user.Principal) && ExternalIdentity.From(user.Principal) is { } identity
        ? identity : throw new RequestAccessDeniedException();
    public async Task EnsureManageAsync(IEnumerable<string> entities, CancellationToken ct)
    {
        var current = await reader.ReadAsync(Identity, tenant.RequiredTenantId, ct);
        if (!current.IsActive || !current.Permissions.Contains(WebhookPermissions.Manage) ||
            entities.Any(e => catalog.ReadPermission(e) is not { } p || !current.Permissions.Contains(p))) throw new RequestAccessDeniedException();
    }
    public async Task EnsureDispatchAsync(WebhookSubscription sub, string entityType, CancellationToken ct)
    {
        if (!sub.IsActive || !sub.EntityTypes.Contains(entityType)) throw new RequestAccessDeniedException();
        var sponsor = await reader.ReadAsync(new(sub.SponsorIssuer, sub.SponsorSubject), tenant.RequiredTenantId, ct);
        if (!sponsor.IsActive || catalog.ReadPermission(entityType) is not { } p || !sponsor.Permissions.Contains(p)) throw new RequestAccessDeniedException();
    }
}
