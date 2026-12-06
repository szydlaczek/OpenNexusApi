using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;

namespace OpenNexus.Modules.Customers.Features.DeleteCustomer;

internal static class DeleteCustomerEndpoint
{
    public static void Map(RouteGroupBuilder group) => group.MapDelete("/{id:guid}", HandleAsync)
        .WithName("DeleteCustomer").RequireAuthorization(CustomerPermissions.Delete)
        .Produces(StatusCodes.Status204NoContent).Produces(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(Guid id, CustomersDbContext db, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.SingleOrDefaultAsync(entity => entity.Id == id, cancellationToken);
        if (customer is null)
        {
            return Results.NotFound();
        }

        db.Customers.Remove(customer);
        await db.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }
}
