using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Features.Roles;

internal static class RoleEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/permissions", (PermissionCatalog catalog) => Results.Ok(catalog.All))
            .WithTags("Directory").WithName("GetPermissions").RequireAuthorization(DirectoryPermissions.RolesRead)
            .Produces<IReadOnlyList<string>>();
        var group = endpoints.MapGroup("/api/roles").WithTags("Directory");
        group.MapGet("", ListAsync).WithName("GetRoles").RequireAuthorization(DirectoryPermissions.RolesRead)
            .Produces<PagedResult<RoleResponse>>().ProducesValidationProblem();
        group.MapGet("/{id:guid}", GetAsync).WithName("GetRole").RequireAuthorization(DirectoryPermissions.RolesRead)
            .Produces<RoleResponse>().Produces(StatusCodes.Status404NotFound);
        group.MapPost("", CreateAsync).WithName("CreateRole").RequireAuthorization(DirectoryPermissions.RolesManage)
            .AddEndpointFilter<ValidationFilter<RoleInput>>().Produces<RoleResponse>(StatusCodes.Status201Created).ProducesValidationProblem();
        group.MapPut("/{id:guid}", UpdateAsync).WithName("UpdateRole").RequireAuthorization(DirectoryPermissions.RolesManage)
            .AddEndpointFilter<ValidationFilter<RoleInput>>().Produces<RoleResponse>().ProducesValidationProblem();
        group.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteRole").RequireAuthorization(DirectoryPermissions.RolesManage)
            .Produces(StatusCodes.Status204NoContent);
    }

    private static async Task<IResult> GetAsync(Guid id, DirectoryDbContext db, DirectoryOperations operations,
        CancellationToken cancellationToken)
    {
        var role = await db.Roles.AsNoTracking().SingleOrDefaultAsync(role => role.Id == id, cancellationToken);
        return role is null ? Results.NotFound() : Results.Ok(operations.RoleResponse(role));
    }

    private static async Task<IResult> ListAsync(DirectoryDbContext db, DirectoryOperations operations,
        CancellationToken cancellationToken, int page = 1, int pageSize = 20)
    {
        if (!DirectoryValidation.ValidPage(page, pageSize)) return DirectoryValidation.InvalidPage();
        var query = db.Roles.AsNoTracking();
        var total = await query.CountAsync(cancellationToken);
        var roles = await query.OrderBy(role => role.Name).ThenBy(role => role.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(cancellationToken);
        return Results.Ok(new PagedResult<RoleResponse>(roles.Select(operations.RoleResponse).ToArray(), page, pageSize, total));
    }

    private static async Task<IResult> CreateAsync(RoleInput input, ClaimsPrincipal user, DirectoryDbContext db,
        DirectoryOperations operations, CancellationToken cancellationToken)
    {
        var actor = await operations.AccessAsync(user, cancellationToken);
        if (!input.Permissions.All(actor.Permissions.Contains)) return Results.Forbid();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await operations.LockTenantAsync(cancellationToken) is not { IsActive: true }) return Results.Forbid();
        var role = new Role { Name = input.Name.Trim(), Permissions = input.Permissions.Order(StringComparer.Ordinal).ToArray() };
        db.Roles.Add(role);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Created($"/api/roles/{role.Id}", operations.RoleResponse(role));
    }

    private static async Task<IResult> UpdateAsync(Guid id, RoleInput input, ClaimsPrincipal user, DirectoryDbContext db,
        DirectoryOperations operations, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await operations.LockTenantAsync(cancellationToken) is not { IsActive: true }) return Results.Forbid();
        var role = await db.Roles.SingleOrDefaultAsync(role => role.Id == id, cancellationToken);
        if (role is null) return Results.NotFound();
        if (role.IsOwner) return DirectoryValidation.Conflict("The system Owner role cannot be edited.");
        var actor = await operations.AccessAsync(user, cancellationToken);
        if (!operations.CanGrant(actor, role) || !input.Permissions.All(actor.Permissions.Contains)) return Results.Forbid();
        role.Name = input.Name.Trim();
        role.Permissions = input.Permissions.Order(StringComparer.Ordinal).ToArray();
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Ok(operations.RoleResponse(role));
    }

    private static async Task<IResult> DeleteAsync(Guid id, ClaimsPrincipal user, DirectoryDbContext db,
        DirectoryOperations operations, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await operations.LockTenantAsync(cancellationToken) is not { IsActive: true }) return Results.Forbid();
        var role = await db.Roles.SingleOrDefaultAsync(role => role.Id == id, cancellationToken);
        if (role is null) return Results.NotFound();
        if (role.IsOwner) return DirectoryValidation.Conflict("The system Owner role cannot be deleted.");
        if (!operations.CanGrant(await operations.AccessAsync(user, cancellationToken), role)) return Results.Forbid();
        if (await db.MembershipRoles.AnyAsync(assignment => assignment.RoleId == id, cancellationToken))
            return DirectoryValidation.Conflict("The role is still assigned to a membership.");
        db.Roles.Remove(role);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.NoContent();
    }
}
