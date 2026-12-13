using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Services;

internal sealed class MembershipAccessReader(DirectoryDbContext db, PermissionCatalog catalog) : IMembershipAccessReader
{
    public async Task<TenantAccess> ReadAsync(ExternalIdentity identity, Guid tenantId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty || !await db.Tenants.AnyAsync(t => t.Id == tenantId && t.IsActive, ct)) return TenantAccess.Denied;
        // A background caller has no HTTP tenant. Explicit tenant/identity predicates and composite
        // assignment FKs constrain the complete Include graph even with query filters disabled.
        var member = await db.Memberships.IgnoreQueryFilters().AsNoTracking()
            .Include(m => m.Roles).ThenInclude(a => a.Role)
            .SingleOrDefaultAsync(m => m.TenantId == tenantId && m.IsActive &&
                m.User.Issuer == identity.Issuer && m.User.Subject == identity.Subject, ct);
        if (member is null) return TenantAccess.Denied;
        var owner = member.Roles.Any(a => a.Role.IsOwner);
        var grants = (owner ? catalog.All : member.Roles.SelectMany(a => a.Role.Permissions))
            .Where(catalog.Contains).ToHashSet(StringComparer.Ordinal);
        return new(true, owner, grants);
    }
}
