using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Platform.Core.Contracts;

namespace OpenNexus.Modules.Customers.Features.GetCustomers;

internal static class GetCustomersEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("", ListAsync).WithName("GetCustomers")
            .RequireAuthorization(CustomerPermissions.Read)
            .Produces<PagedResult<CustomerResponse>>()
            .ProducesValidationProblem();
        group.MapGet("/{id:guid}", GetAsync).WithName("GetCustomer")
            .RequireAuthorization(CustomerPermissions.Read)
            .Produces<CustomerResponse>().Produces(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> ListAsync(
        CustomersDbContext db, CancellationToken cancellationToken,
        int page = 1, int pageSize = 20, string? search = null, string? status = null)
    {
        if (page is < 1 or > 1_000_000 || pageSize is < 1 or > 100 || search?.Length > 200 ||
            (status is not null && status is not ("Lead" or "Active" or "Inactive")))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["query"] = ["Use page 1..1000000, pageSize 1..100, search up to 200 characters and a valid status."]
            });
        }

        var query = db.Customers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(customer => customer.Name.Contains(term) ||
                (customer.Email != null && customer.Email.Contains(term)));
        }
        if (status is not null)
        {
            query = query.Where(customer => customer.Status == status);
        }

        var total = await query.CountAsync(cancellationToken);
        var customers = await query.OrderBy(customer => customer.Name).ThenBy(customer => customer.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return Results.Ok(new PagedResult<CustomerResponse>(
            customers.Select(CustomerResponse.From).ToArray(), page, pageSize, total));
    }

    private static async Task<IResult> GetAsync(Guid id, CustomersDbContext db, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(entity => entity.Id == id, cancellationToken);
        return customer is null ? Results.NotFound() : Results.Ok(CustomerResponse.From(customer));
    }
}
