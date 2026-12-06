using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Services;

internal sealed class DirectoryOperations(
    DirectoryDbContext db, ITenantContext tenantContext, IUserAccessService accessService, PermissionCatalog catalog)
{
    public Guid TenantId => tenantContext.RequiredTenantId;

    public Task<TenantAccess> AccessAsync(ClaimsPrincipal user, CancellationToken cancellationToken) =>
        accessService.GetAccessAsync(user, TenantId, cancellationToken);

    public Task<Tenant?> LockTenantAsync(CancellationToken cancellationToken) => db.Tenants
        .FromSqlInterpolated($"SELECT * FROM directory.tenants WHERE \"Id\" = {TenantId} FOR UPDATE")
        .SingleOrDefaultAsync(cancellationToken);

    public async Task<List<Role>?> GetRolesAsync(Guid[] ids, CancellationToken cancellationToken)
    {
        var roles = await db.Roles.Where(role => ids.Contains(role.Id)).ToListAsync(cancellationToken);
        if (roles.Count != ids.Length) return null;
        return roles;
    }

    public bool CanGrant(TenantAccess actor, Role role) => role.IsOwner ? actor.IsOwner :
        role.Permissions.All(actor.Permissions.Contains);

    public RoleResponse RoleResponse(Role role) => new(role.Id, role.Name, role.IsOwner,
        role.IsOwner ? catalog.All.ToArray() : role.Permissions);

    public static Task<UserProfile?> FindUserAsync(DirectoryDbContext context, ExternalIdentity identity,
        CancellationToken cancellationToken) => context.Users.SingleOrDefaultAsync(user =>
        user.Issuer == identity.Issuer && user.Subject == identity.Subject, cancellationToken);

    public static MembershipRole Assignment(Role role) => new() { RoleId = role.Id, Role = role };

}
