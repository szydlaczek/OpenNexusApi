using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Customers.Permissions;

namespace OpenNexus.Modules.Customers.Features.DeleteCustomer;

internal static class DeleteCustomerEndpoint
{
    public static void Map(RouteGroupBuilder group) => group.MapDelete("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            await sender.Send(new DeleteCustomerCommand(id), ct) ? Results.NoContent() : Results.NotFound())
        .WithName("DeleteCustomer").RequireAuthorization(CustomerPermissions.Delete)
        .Produces(StatusCodes.Status204NoContent).Produces(StatusCodes.Status404NotFound);
}
