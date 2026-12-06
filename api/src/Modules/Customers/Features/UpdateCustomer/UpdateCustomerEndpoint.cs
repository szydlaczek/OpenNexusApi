using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;

namespace OpenNexus.Modules.Customers.Features.UpdateCustomer;

internal static class UpdateCustomerEndpoint
{
    public static void Map(RouteGroupBuilder group) => group.MapPut("/{id:guid}", HandleAsync)
        .WithName("UpdateCustomer")
        .RequireAuthorization(CustomerPermissions.Update)
        .AddEndpointFilter<CustomerValidationFilter>()
        .Produces<CustomerResponse>().Produces(StatusCodes.Status404NotFound).ProducesValidationProblem();

    private static async Task<IResult> HandleAsync(
        Guid id, CustomerInput input, CustomersDbContext db, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.SingleOrDefaultAsync(entity => entity.Id == id, cancellationToken);
        if (customer is null)
        {
            return Results.NotFound();
        }

        customer.Name = input.Name.Trim();
        customer.Email = input.Email?.Trim();
        customer.Phone = input.Phone?.Trim();
        customer.Status = input.Status;
        customer.CustomFields = JsonDocument.Parse(input.CustomFields?.GetRawText() ?? "{}");
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(CustomerResponse.From(customer));
    }
}
