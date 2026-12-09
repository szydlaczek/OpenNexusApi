using Wolverine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Customers.Permissions;

namespace OpenNexus.Modules.Customers.Features.DeleteCustomer;

internal static class DeleteCustomerEndpoint
{
    public static void Map(RouteGroupBuilder group) => group.MapDelete("/{id:guid}", async (Guid id, long? expectedVersion, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<bool>(new DeleteCustomerCommand(id, expectedVersion), ct) ? Results.NoContent() : Results.NotFound())
        .WithName("DeleteCustomer").RequireAuthorization(CustomerPermissions.Delete)
        .Produces(StatusCodes.Status204NoContent).Produces(StatusCodes.Status404NotFound).ProducesValidationProblem().Produces(StatusCodes.Status409Conflict);
}
