using Mediator;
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
        group.MapGet("", async (ISender sender, CancellationToken ct, int page = 1, int pageSize = 20) =>
                Results.Ok(await sender.Send(new ListMembershipsQuery(page, pageSize), ct)))
            .WithName("GetMemberships").RequireAuthorization(DirectoryPermissions.MembersRead).Produces<PagedResult<MembershipResponse>>().ProducesValidationProblem();
        group.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                var member = await sender.Send(new GetMembershipQuery(id), ct);
                return member is null ? Results.NotFound() : Results.Ok(member);
            }).WithName("GetMembership").RequireAuthorization(DirectoryPermissions.MembersRead).Produces<MembershipResponse>().Produces(StatusCodes.Status404NotFound);
        group.MapPost("", async (CreateMembershipInput input, ISender sender, CancellationToken ct) =>
            {
                var member = await sender.Send(new CreateMembershipCommand(input), ct);
                return Results.Created($"/api/memberships/{member.Id}", member);
            }).WithName("CreateMembership").RequireAuthorization(DirectoryPermissions.MembersManage).Produces<MembershipResponse>(StatusCodes.Status201Created).ProducesValidationProblem();
        group.MapPut("/{id:guid}", async (Guid id, UpdateMembershipInput input, ISender sender, CancellationToken ct) =>
            {
                var member = await sender.Send(new UpdateMembershipCommand(id, input), ct);
                return member is null ? Results.NotFound() : Results.Ok(member);
            }).WithName("UpdateMembership").RequireAuthorization(DirectoryPermissions.MembersManage).Produces<MembershipResponse>().ProducesValidationProblem();
    }
}
