using Wolverine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;

namespace OpenNexus.Modules.Customers.Features.UpdateCustomer;

internal static class UpdateCustomerEndpoint
{
    public static void Map(RouteGroupBuilder group) => group.MapPut("/{id:guid}", async (Guid id, UpdateCustomerInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var customer = await bus.InvokeAsync<CustomerResponse?>(new UpdateCustomerCommand(id, input), ct);
            return customer is null ? Results.NotFound() : Results.Ok(customer);
        }).WithName("UpdateCustomer").RequireAuthorization(CustomerPermissions.Update)
        .Produces<CustomerResponse>().Produces(StatusCodes.Status404NotFound).ProducesValidationProblem().Produces(StatusCodes.Status409Conflict);
}
