using Wolverine;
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
        group.MapGet("", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20) =>
                Results.Ok(await bus.InvokeAsync<PagedResult<TenantResponse>>(new ListTenantsQuery(page, pageSize), ct)))
            .WithName("GetMyTenants").Produces<PagedResult<TenantResponse>>().ProducesValidationProblem();
        group.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            {
                var tenant = await bus.InvokeAsync<TenantResponse?>(new GetTenantQuery(id), ct);
                return tenant is null ? Results.NotFound() : Results.Ok(tenant);
            }).WithName("GetMyTenant").Produces<TenantResponse>().Produces(StatusCodes.Status404NotFound);
        group.MapPost("", async (CreateTenantInput input, IMessageBus bus, CancellationToken ct) =>
            {
                var tenant = await bus.InvokeAsync<TenantResponse>(new CreateTenantCommand(input), ct);
                return Results.Created($"/api/tenants/{tenant.Id}", tenant);
            }).WithName("CreateTenant").Produces<TenantResponse>(StatusCodes.Status201Created).ProducesValidationProblem();
        group.MapPut("/{id:guid}", async (Guid id, UpdateTenantInput input, IMessageBus bus, CancellationToken ct) =>
            {
                var tenant = await bus.InvokeAsync<TenantResponse?>(new UpdateTenantCommand(id, input), ct);
                return tenant is null ? Results.NotFound() : Results.Ok(tenant);
            }).WithName("UpdateTenant").Produces<TenantResponse>().ProducesValidationProblem().Produces(409);
    }
}
