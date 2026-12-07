using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Platform.Core.Contracts;

namespace OpenNexus.Modules.Customers.Features.GetCustomers;

internal static class GetCustomersEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("", async (ISender sender, CancellationToken ct, int page = 1, int pageSize = 20, string? search = null,
                string? status = null, string? customField = null, string? customValue = null) =>
                Results.Ok(await sender.Send(new ListCustomersQuery(page, pageSize, search, status, customField, customValue), ct)))
            .WithName("GetCustomers").RequireAuthorization(CustomerPermissions.Read)
            .Produces<PagedResult<CustomerResponse>>().ProducesValidationProblem();
        group.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                var customer = await sender.Send(new GetCustomerQuery(id), ct);
                return customer is null ? Results.NotFound() : Results.Ok(customer);
            }).WithName("GetCustomer").RequireAuthorization(CustomerPermissions.Read)
            .Produces<CustomerResponse>().Produces(StatusCodes.Status404NotFound);
    }
}
