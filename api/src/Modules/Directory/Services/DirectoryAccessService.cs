using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Services;

internal sealed class DirectoryAccessService(DirectoryDbContext db, PermissionCatalog catalog) : IUserAccessService
{
    // Request-scoped only. Revocations are read afresh for every HTTP request.
    private readonly Dictionary<(ExternalIdentity, Guid), TenantAccess> accessCache = [];

    public async Task<TenantAccess> GetAccessAsync(ClaimsPrincipal principal, Guid tenantId, CancellationToken cancellationToken)
    {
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
}
