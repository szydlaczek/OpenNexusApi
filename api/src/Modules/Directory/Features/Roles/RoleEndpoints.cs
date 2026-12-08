using Wolverine;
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
        endpoints.MapGet("/api/permissions", async (IMessageBus bus, CancellationToken ct) => Results.Ok(await bus.InvokeAsync<IReadOnlyList<string>>(new GetPermissionsQuery(), ct)))
            .WithTags("Directory").WithName("GetPermissions").RequireAuthorization(DirectoryPermissions.RolesRead).Produces<IReadOnlyList<string>>();
        var group = endpoints.MapGroup("/api/roles").WithTags("Directory");
        group.MapGet("", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20) =>
                Results.Ok(await bus.InvokeAsync<PagedResult<RoleResponse>>(new ListRolesQuery(page, pageSize), ct)))
            .WithName("GetRoles").RequireAuthorization(DirectoryPermissions.RolesRead).Produces<PagedResult<RoleResponse>>().ProducesValidationProblem();
        group.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            {
                var role = await bus.InvokeAsync<RoleResponse?>(new GetRoleQuery(id), ct);
                return role is null ? Results.NotFound() : Results.Ok(role);
            }).WithName("GetRole").RequireAuthorization(DirectoryPermissions.RolesRead).Produces<RoleResponse>().Produces(StatusCodes.Status404NotFound);
        group.MapPost("", async (RoleInput input, IMessageBus bus, CancellationToken ct) =>
            {
                var role = await bus.InvokeAsync<RoleResponse>(new CreateRoleCommand(input), ct);
                return Results.Created($"/api/roles/{role.Id}", role);
            }).WithName("CreateRole").RequireAuthorization(DirectoryPermissions.RolesManage).Produces<RoleResponse>(StatusCodes.Status201Created).ProducesValidationProblem();
        group.MapPut("/{id:guid}", async (Guid id, UpdateRoleInput input, IMessageBus bus, CancellationToken ct) =>
            {
                var role = await bus.InvokeAsync<RoleResponse?>(new UpdateRoleCommand(id, input), ct);
                return role is null ? Results.NotFound() : Results.Ok(role);
            }).WithName("UpdateRole").RequireAuthorization(DirectoryPermissions.RolesManage).Produces<RoleResponse>().ProducesValidationProblem().Produces(409);
        group.MapDelete("/{id:guid}", async (Guid id, long? expectedVersion, IMessageBus bus, CancellationToken ct) =>
                await bus.InvokeAsync<bool>(new DeleteRoleCommand(id, expectedVersion), ct) ? Results.NoContent() : Results.NotFound())
            .WithName("DeleteRole").RequireAuthorization(DirectoryPermissions.RolesManage).Produces(StatusCodes.Status204NoContent).ProducesValidationProblem().Produces(409);
    }
}
