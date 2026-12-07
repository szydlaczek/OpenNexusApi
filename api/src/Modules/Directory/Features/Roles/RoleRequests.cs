using Mediator;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Features.Roles;

public sealed record GetPermissionsQuery() : PermissionRequest<IReadOnlyList<string>>(DirectoryPermissions.RolesRead);
public sealed record GetRoleQuery(Guid Id) : PermissionRequest<RoleResponse?>(DirectoryPermissions.RolesRead);
public sealed record ListRolesQuery(int Page = 1, int PageSize = 20)
    : PermissionRequest<PagedResult<RoleResponse>>(DirectoryPermissions.RolesRead), IPagedRequest;
public sealed record CreateRoleCommand(RoleInput Input) : PermissionRequest<RoleResponse>(DirectoryPermissions.RolesManage), IHasInput<RoleInput>;
public sealed record UpdateRoleCommand(Guid Id, RoleInput Input) : PermissionRequest<RoleResponse?>(DirectoryPermissions.RolesManage), IHasInput<RoleInput>;
public sealed record DeleteRoleCommand(Guid Id) : PermissionRequest<bool>(DirectoryPermissions.RolesManage);

public sealed class GetPermissionsHandler(PermissionCatalog catalog) : IRequestHandler<GetPermissionsQuery, IReadOnlyList<string>>
{
    public ValueTask<IReadOnlyList<string>> Handle(GetPermissionsQuery request, CancellationToken ct) => ValueTask.FromResult(catalog.All);
}

public sealed class GetRoleHandler(DirectoryDbContext db, DirectoryOperations operations) : IRequestHandler<GetRoleQuery, RoleResponse?>
{
    public async ValueTask<RoleResponse?> Handle(GetRoleQuery request, CancellationToken ct)
    {
        var role = await db.Roles.AsNoTracking().SingleOrDefaultAsync(role => role.Id == request.Id, ct);
        return role is null ? null : operations.RoleResponse(role);
    }
}

public sealed class ListRolesHandler(DirectoryDbContext db, DirectoryOperations operations)
    : IRequestHandler<ListRolesQuery, PagedResult<RoleResponse>>
{
    public async ValueTask<PagedResult<RoleResponse>> Handle(ListRolesQuery request, CancellationToken ct)
    {
        var query = db.Roles.AsNoTracking();
        var total = await query.CountAsync(ct);
        var roles = await query.OrderBy(role => role.Name).ThenBy(role => role.Id)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToArrayAsync(ct);
        return new PagedResult<RoleResponse>(roles.Select(operations.RoleResponse).ToArray(), request.Page, request.PageSize, total);
    }
}

public sealed class CreateRoleHandler(DirectoryDbContext db, DirectoryOperations operations) : IRequestHandler<CreateRoleCommand, RoleResponse>
{
    public async ValueTask<RoleResponse> Handle(CreateRoleCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await operations.LockActiveTenantAsync(ct);
        var actor = await operations.ActorAsync(ct);
        var role = Role.Create(operations.TenantId, request.Input.Name, request.Input.Permissions, actor);
        db.Roles.Add(role);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return operations.RoleResponse(role);
    }
}

public sealed class UpdateRoleHandler(DirectoryDbContext db, DirectoryOperations operations) : IRequestHandler<UpdateRoleCommand, RoleResponse?>
{
    public async ValueTask<RoleResponse?> Handle(UpdateRoleCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await operations.LockActiveTenantAsync(ct);
        var role = await db.Roles.SingleOrDefaultAsync(role => role.Id == request.Id, ct);
        if (role is null) return null;
        role.Update(request.Input.Name, request.Input.Permissions, await operations.ActorAsync(ct));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return operations.RoleResponse(role);
    }
}

public sealed class DeleteRoleHandler(DirectoryDbContext db, DirectoryOperations operations) : IRequestHandler<DeleteRoleCommand, bool>
{
    public async ValueTask<bool> Handle(DeleteRoleCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await operations.LockActiveTenantAsync(ct);
        var role = await db.Roles.SingleOrDefaultAsync(role => role.Id == request.Id, ct);
        if (role is null) return false;
        var hasAssignments = await db.MembershipRoles.AnyAsync(assignment => assignment.RoleId == role.Id, ct);
        role.EnsureCanDelete(await operations.ActorAsync(ct), hasAssignments);
        db.Roles.Remove(role);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
