using Wolverine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;

namespace OpenNexus.Modules.Customers.Features.UpdateCustomer;

internal static class UpdateCustomerEndpoint
{
    public static void Map(RouteGroupBuilder group) => group.MapPut("/{id:guid}", async (Guid id, UpdateCustomerInput input, IMessageBus bus, CancellationToken ct, bool preserveCustomFields = false) =>
        {
            var customer = await bus.InvokeAsync<CustomerResponse?>(new UpdateCustomerCommand(id, input, preserveCustomFields), ct);
            return customer is null ? Results.NotFound() : Results.Ok(customer);
        }).WithName("UpdateCustomer").RequireAuthorization(CustomerPermissions.Update)
        .WithDescription("Set preserveCustomFields=true and omit customFields to edit only basic details. Otherwise writable custom fields are replaced.")
        .Produces<CustomerResponse>().Produces(StatusCodes.Status404NotFound).ProducesValidationProblem().Produces(StatusCodes.Status409Conflict);
}
