using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;

namespace OpenNexus.Modules.Customers.Features.CreateCustomer;

internal static class CreateCustomerEndpoint
{
    public static void Map(RouteGroupBuilder group) => group.MapPost("", async (CustomerInput input, ISender sender, CancellationToken ct) =>
        {
            var customer = await sender.Send(new CreateCustomerCommand(input), ct);
            return Results.Created($"/api/customers/{customer.Id}", customer);
        }).WithName("CreateCustomer").RequireAuthorization(CustomerPermissions.Create)
        .Produces<CustomerResponse>(StatusCodes.Status201Created).ProducesValidationProblem();
}
