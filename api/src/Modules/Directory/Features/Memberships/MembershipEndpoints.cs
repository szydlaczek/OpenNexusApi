using Wolverine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Platform.Core.Contracts;

namespace OpenNexus.Modules.Directory.Features.Memberships;

internal static class MembershipEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/memberships").WithTags("Directory");
        group.MapGet("", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20) =>
                Results.Ok(await bus.InvokeAsync<PagedResult<MembershipResponse>>(new ListMembershipsQuery(page, pageSize), ct)))
            .WithName("GetMemberships").RequireAuthorization(DirectoryPermissions.MembersRead).Produces<PagedResult<MembershipResponse>>().ProducesValidationProblem();
        group.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            {
                var member = await bus.InvokeAsync<MembershipResponse?>(new GetMembershipQuery(id), ct);
                return member is null ? Results.NotFound() : Results.Ok(member);
            }).WithName("GetMembership").RequireAuthorization(DirectoryPermissions.MembersRead).Produces<MembershipResponse>().Produces(StatusCodes.Status404NotFound);
        group.MapPost("", async (CreateMembershipInput input, IMessageBus bus, CancellationToken ct) =>
            {
                var member = await bus.InvokeAsync<MembershipResponse>(new CreateMembershipCommand(input), ct);
                return Results.Created($"/api/memberships/{member.Id}", member);
            }).WithName("CreateMembership").RequireAuthorization(DirectoryPermissions.MembersManage).Produces<MembershipResponse>(StatusCodes.Status201Created).ProducesValidationProblem();
        group.MapPut("/{id:guid}", async (Guid id, UpdateMembershipInput input, IMessageBus bus, CancellationToken ct) =>
            {
                var member = await bus.InvokeAsync<MembershipResponse?>(new UpdateMembershipCommand(id, input), ct);
                return member is null ? Results.NotFound() : Results.Ok(member);
            }).WithName("UpdateMembership").RequireAuthorization(DirectoryPermissions.MembersManage).Produces<MembershipResponse>().ProducesValidationProblem().Produces(409);
    }
}
