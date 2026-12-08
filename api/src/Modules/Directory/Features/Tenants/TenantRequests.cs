using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Features.Tenants;

public sealed record GetTenantQuery(Guid Id) : IdentityRequest<TenantResponse?>;
public sealed record ListTenantsQuery(int Page = 1, int PageSize = 20) : IdentityRequest<PagedResult<TenantResponse>>, IPagedRequest;
public sealed record CreateTenantCommand(CreateTenantInput Input) : IdentityRequest<TenantResponse>, IHasInput<CreateTenantInput>;
public sealed record UpdateTenantCommand(Guid Id, UpdateTenantInput Input) : IdentityRequest<TenantResponse?>, IHasInput<UpdateTenantInput>;

public sealed class GetTenantHandler(DirectoryDbContext db, ICurrentUser user, IOptions<ProvisioningOptions> options)
{
    public async ValueTask<TenantResponse?> Handle(GetTenantQuery request, CancellationToken ct)
    {
        var identity = ExternalIdentity.From(user.Principal)!;
        // Provisioners can read target tenant/version for safe restoration, never business data.
        var provisioner = options.Value.Allows(user.Principal);
        var member = await db.Memberships.IgnoreQueryFilters().AnyAsync(member => member.TenantId == request.Id && member.IsActive &&
            member.User.Issuer == identity.Issuer && member.User.Subject == identity.Subject, ct);
        if (!provisioner && !member) return null;
        return await db.Tenants.AsNoTracking().Where(tenant => tenant.Id == request.Id && (tenant.IsActive || provisioner))
            .Select(tenant => new TenantResponse(tenant.Id, tenant.Name, tenant.IsActive, tenant.Version)).SingleOrDefaultAsync(ct);
    }
}

public sealed class ListTenantsHandler(DirectoryDbContext db, ICurrentUser user)
{
    public async ValueTask<PagedResult<TenantResponse>> Handle(ListTenantsQuery request, CancellationToken ct)
    {
        var identity = ExternalIdentity.From(user.Principal)!;
        var tenantIds = db.Memberships.IgnoreQueryFilters().Where(member => member.IsActive &&
            member.User.Issuer == identity.Issuer && member.User.Subject == identity.Subject).Select(member => member.TenantId);
        var query = db.Tenants.AsNoTracking().Where(tenant => tenant.IsActive && tenantIds.Contains(tenant.Id));
        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(tenant => tenant.Name).ThenBy(tenant => tenant.Id)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize)
            .Select(tenant => new TenantResponse(tenant.Id, tenant.Name, tenant.IsActive, tenant.Version)).ToArrayAsync(ct);
        return new PagedResult<TenantResponse>(items, request.Page, request.PageSize, total);
    }
}

public sealed class CreateTenantHandler(IOptions<ProvisioningOptions> options, DbContextOptions<DirectoryDbContext> dbOptions,
    ICurrentUser user, PermissionCatalog catalog, OpenNexus.Platform.Core.Events.IAuditActor auditActor)
{
    public async ValueTask<TenantResponse> Handle(CreateTenantCommand request, CancellationToken ct)
    {
        if (!options.Value.Allows(user.Principal)) throw new RequestAccessDeniedException();
        var tenant = Tenant.Create(request.Input.Name, request.Input.Id);
        await using var db = new DirectoryDbContext(dbOptions, new ProvisioningTenantContext(tenant.Id), auditActor);
        var identity = ExternalIdentity.From(user.Principal)!;
        var profile = await DirectoryOperations.FindUserAsync(db, identity, ct);
        if (profile is null)
        {
            profile = UserProfile.Create(new UserIdentity(identity.Issuer, identity.Subject), identity.Subject[..Math.Min(identity.Subject.Length, 200)]);
            db.Users.Add(profile);
        }
        var ownerRole = Role.CreateOwner(tenant.Id);
        var actor = new DirectoryActor(tenant.Id, true, catalog.All);
        db.Tenants.Add(tenant);
        db.Roles.Add(ownerRole);
        db.Memberships.Add(Membership.Create(tenant.Id, profile, [ownerRole], actor));
        await db.SaveChangesAsync(ct);
        return new TenantResponse(tenant.Id, tenant.Name, tenant.IsActive, tenant.Version);
    }

    private sealed record ProvisioningTenantContext(Guid? TenantId) : ITenantContext;
}

public sealed class UpdateTenantHandler(IOptions<ProvisioningOptions> options, DirectoryDbContext db,
    ITenantContext tenant, IUserAccessService accessService, ICurrentUser user)
{
    public async ValueTask<TenantResponse?> Handle(UpdateTenantCommand request, CancellationToken ct)
    {
        var provisioningAdministrator = options.Value.Allows(user.Principal);
        if (!provisioningAdministrator)
        {
            if (tenant.TenantId != request.Id) return null;
            var access = await accessService.GetAccessAsync(user.Principal, request.Id, ct);
            if (!access.IsActive || !access.Permissions.Contains(DirectoryPermissions.TenantsManage)) throw new RequestAccessDeniedException();
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var entity = await db.Tenants.FromSqlInterpolated($"SELECT * FROM directory.tenants WHERE \"Id\" = {request.Id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (entity is null) return null;
        entity.Update(request.Input.ExpectedVersion!.Value, request.Input.Name, request.Input.IsActive, provisioningAdministrator);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new TenantResponse(entity.Id, entity.Name, entity.IsActive, entity.Version);
    }
}
