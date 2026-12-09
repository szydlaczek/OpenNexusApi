using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Services;

internal sealed class DirectoryAccessService(DirectoryDbContext db, PermissionCatalog catalog, TimeProvider time) : IUserAccessService
{
    // Request-scoped only. Revocations are read afresh for every HTTP request.
    private readonly Dictionary<(ExternalIdentity, Guid), TenantAccess> accessCache = [];
    private readonly Dictionary<(Guid, Guid, long), TenantAccess> keyCache = [];

    public async Task<TenantAccess> GetAccessAsync(ClaimsPrincipal principal, Guid tenantId, CancellationToken cancellationToken)
    {
        if (ApiKeyPrincipal.IsMachine(principal))
            return await KeyAccessAsync(ApiKeyPrincipal.From(principal), tenantId, cancellationToken);
        var identity = ExternalIdentity.From(principal);
        if (identity is null || tenantId == Guid.Empty) return TenantAccess.Denied;
        if (accessCache.TryGetValue((identity, tenantId), out var cached)) return cached;
        var active = await db.Tenants.AnyAsync(tenant => tenant.Id == tenantId && tenant.IsActive, cancellationToken);
        if (!active) return TenantAccess.Denied;
        var membership = await db.Memberships.AsNoTracking()
            .Include(member => member.Roles).ThenInclude(assignment => assignment.Role)
            .SingleOrDefaultAsync(member => member.TenantId == tenantId && member.IsActive &&
                member.User.Issuer == identity.Issuer && member.User.Subject == identity.Subject, cancellationToken);
        if (membership is null) return TenantAccess.Denied;
        var owner = membership.Roles.Any(assignment => assignment.Role.IsOwner);
        var permissions = (owner ? catalog.All : membership.Roles.SelectMany(assignment => assignment.Role.Permissions))
            .Where(catalog.Contains).ToHashSet(StringComparer.Ordinal);
        var access = new TenantAccess(true, owner, permissions);
        accessCache[(identity, tenantId)] = access;
        return access;
    }

    private async Task<TenantAccess> KeyAccessAsync(ApiKeyIdentity? identity, Guid tenantId, CancellationToken ct)
    {
        if (identity is null || tenantId != identity.TenantId) return TenantAccess.Denied;
        var cacheId = (identity.Id, tenantId, identity.CredentialVersion);
        if (keyCache.TryGetValue(cacheId, out var cached)) return cached;
        // Authentication may still be establishing HttpContext.User. Every bypass has an explicit verified tenant predicate.
        var key = await db.ApiKeys.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(k => k.Id == identity.Id && k.TenantId == tenantId, ct);
        if (key is null || key.CredentialVersion != identity.CredentialVersion || !key.IsLive(time.GetUtcNow()) ||
            !await db.Tenants.AnyAsync(t => t.Id == tenantId && t.IsActive, ct)) return TenantAccess.Denied;
        var sponsor = await db.Memberships.IgnoreQueryFilters().AsNoTracking().Include(m => m.Roles).ThenInclude(a => a.Role)
            .SingleOrDefaultAsync(m => m.Id == key.SponsorMembershipId && m.TenantId == tenantId && m.IsActive, ct);
        if (sponsor is null) return TenantAccess.Denied;
        var sponsorGrants = (sponsor.Roles.Any(a => a.Role.IsOwner) ? catalog.All : sponsor.Roles.SelectMany(a => a.Role.Permissions)).ToHashSet(StringComparer.Ordinal);
        var grants = key.Permissions.Where(p => catalog.ApiKeyPermissions.Contains(p) && sponsorGrants.Contains(p)).ToHashSet(StringComparer.Ordinal);
        var result = new TenantAccess(true, false, grants);
        keyCache[cacheId] = result;
        return result;
    }
}
