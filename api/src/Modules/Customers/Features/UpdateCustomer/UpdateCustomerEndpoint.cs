using Wolverine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;

namespace OpenNexus.Modules.Customers.Features.UpdateCustomer;

internal static class UpdateCustomerEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPut("/{id:guid}", (Guid id, UpdateCustomerInput input, IMessageBus bus, CancellationToken ct) =>
                Execute(new UpdateCustomerCommand(id, input), bus, ct))
            .WithName("UpdateCustomer").RequireAuthorization(CustomerPermissions.Update)
            .Produces<CustomerResponse>().Produces(StatusCodes.Status404NotFound).ProducesValidationProblem().Produces(StatusCodes.Status409Conflict);

        group.MapPut("/{id:guid}/basic-details", (Guid id, UpdateCustomerBasicDetailsInput input, IMessageBus bus, CancellationToken ct) =>
                Execute(new UpdateCustomerCommand(id, input.ToInput(), PreserveCustomFields: true), bus, ct))
            .WithName("UpdateCustomerBasicDetails").RequireAuthorization(CustomerPermissions.Update)
            .WithDescription("Send name, email, phone, status and expectedVersion only. Stored custom fields are preserved. Never fall back to the full PUT.")
            .Produces<CustomerResponse>().Produces(StatusCodes.Status404NotFound).ProducesValidationProblem().Produces(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> Execute(UpdateCustomerCommand command, IMessageBus bus, CancellationToken ct)
    {
        var customer = await bus.InvokeAsync<CustomerResponse?>(command, ct);
        return customer is null ? Results.NotFound() : Results.Ok(customer);
    }
}
