using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Platform.Core.Contracts;

namespace OpenNexus.Modules.Directory.Features.Roles;

internal static class RoleEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/permissions", async (ISender sender, CancellationToken ct) => Results.Ok(await sender.Send(new GetPermissionsQuery(), ct)))
            .WithTags("Directory").WithName("GetPermissions").RequireAuthorization(DirectoryPermissions.RolesRead).Produces<IReadOnlyList<string>>();
        var group = endpoints.MapGroup("/api/roles").WithTags("Directory");
        group.MapGet("", async (ISender sender, CancellationToken ct, int page = 1, int pageSize = 20) =>
                Results.Ok(await sender.Send(new ListRolesQuery(page, pageSize), ct)))
            .WithName("GetRoles").RequireAuthorization(DirectoryPermissions.RolesRead).Produces<PagedResult<RoleResponse>>().ProducesValidationProblem();
        group.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                var role = await sender.Send(new GetRoleQuery(id), ct);
                return role is null ? Results.NotFound() : Results.Ok(role);
            }).WithName("GetRole").RequireAuthorization(DirectoryPermissions.RolesRead).Produces<RoleResponse>().Produces(StatusCodes.Status404NotFound);
        group.MapPost("", async (RoleInput input, ISender sender, CancellationToken ct) =>
            {
                var role = await sender.Send(new CreateRoleCommand(input), ct);
                return Results.Created($"/api/roles/{role.Id}", role);
            }).WithName("CreateRole").RequireAuthorization(DirectoryPermissions.RolesManage).Produces<RoleResponse>(StatusCodes.Status201Created).ProducesValidationProblem();
        group.MapPut("/{id:guid}", async (Guid id, RoleInput input, ISender sender, CancellationToken ct) =>
            {
                var role = await sender.Send(new UpdateRoleCommand(id, input), ct);
                return role is null ? Results.NotFound() : Results.Ok(role);
            }).WithName("UpdateRole").RequireAuthorization(DirectoryPermissions.RolesManage).Produces<RoleResponse>().ProducesValidationProblem();
        group.MapDelete("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new DeleteRoleCommand(id), ct) ? Results.NoContent() : Results.NotFound())
            .WithName("DeleteRole").RequireAuthorization(DirectoryPermissions.RolesManage).Produces(StatusCodes.Status204NoContent);
    }
}
