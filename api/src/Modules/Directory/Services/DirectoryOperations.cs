using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Services;

// Application/persistence coordination; business decisions live in Domain.
public sealed class DirectoryOperations(DirectoryDbContext db, ITenantContext tenantContext,
    IUserAccessService accessService, ICurrentUser user, PermissionCatalog catalog)
{
    public Guid TenantId => tenantContext.RequiredTenantId;

    public async Task<DirectoryActor> ActorAsync(CancellationToken cancellationToken)
    {
        var access = await accessService.GetAccessAsync(user.Principal, TenantId, cancellationToken);
        if (!access.IsActive) throw new RequestAccessDeniedException();
        return new DirectoryActor(TenantId, access.IsOwner, access.Permissions);
    }

    public async Task<Tenant> LockActiveTenantAsync(CancellationToken cancellationToken)
    {
        var tenant = await db.Tenants
            .FromSqlInterpolated($"SELECT * FROM directory.tenants WHERE \"Id\" = {TenantId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (tenant is null || !tenant.IsActive) throw new RequestAccessDeniedException();
        return tenant;
    }

    public async Task<List<Role>> GetRolesAsync(Guid[] ids, CancellationToken cancellationToken)
    {
        var roles = await db.Roles.Where(role => ids.Contains(role.Id)).ToListAsync(cancellationToken);
        if (roles.Count != ids.Length)
            throw new ValidationException([new ValidationFailure("roleIds", "Every role must belong to the current tenant.")]);
        return roles;
    }

    public RoleResponse RoleResponse(Role role) => new(role.Id, role.Name, role.IsOwner,
        role.IsOwner ? catalog.All.ToArray() : role.Permissions.ToArray(), role.Version);

    public static Task<UserProfile?> FindUserAsync(DirectoryDbContext db, ExternalIdentity identity, CancellationToken ct) =>
        db.Users.SingleOrDefaultAsync(user => user.Issuer == identity.Issuer && user.Subject == identity.Subject, ct);
}
