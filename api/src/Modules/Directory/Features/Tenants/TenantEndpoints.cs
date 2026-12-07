using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Features.Tenants;

internal static class TenantEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/tenants").WithTags("Directory").RequireAuthorization(SecurityPolicies.AuthenticatedIdentity);
        group.MapGet("", async (ISender sender, CancellationToken ct, int page = 1, int pageSize = 20) =>
                Results.Ok(await sender.Send(new ListTenantsQuery(page, pageSize), ct)))
            .WithName("GetMyTenants").Produces<PagedResult<TenantResponse>>().ProducesValidationProblem();
        group.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                var tenant = await sender.Send(new GetTenantQuery(id), ct);
                return tenant is null ? Results.NotFound() : Results.Ok(tenant);
            }).WithName("GetMyTenant").Produces<TenantResponse>().Produces(StatusCodes.Status404NotFound);
        group.MapPost("", async (CreateTenantInput input, ISender sender, CancellationToken ct) =>
            {
                var tenant = await sender.Send(new CreateTenantCommand(input), ct);
                return Results.Created($"/api/tenants/{tenant.Id}", tenant);
            }).WithName("CreateTenant").Produces<TenantResponse>(StatusCodes.Status201Created).ProducesValidationProblem();
        group.MapPut("/{id:guid}", async (Guid id, UpdateTenantInput input, ISender sender, CancellationToken ct) =>
            {
                var tenant = await sender.Send(new UpdateTenantCommand(id, input), ct);
                return tenant is null ? Results.NotFound() : Results.Ok(tenant);
            }).WithName("UpdateTenant").Produces<TenantResponse>().ProducesValidationProblem();
    }
}
