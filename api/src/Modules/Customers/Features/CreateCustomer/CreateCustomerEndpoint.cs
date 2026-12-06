using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Domain;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Platform.Core.Events;

namespace OpenNexus.Modules.Customers.Features.CreateCustomer;

internal static class CreateCustomerEndpoint
{
    public static void Map(RouteGroupBuilder group) => group.MapPost("", HandleAsync)
        .WithName("CreateCustomer")
        .RequireAuthorization(CustomerPermissions.Create)
        .AddEndpointFilter<CustomerValidationFilter>()
        .Produces<CustomerResponse>(StatusCodes.Status201Created)
        .ProducesValidationProblem();

    private static async Task<IResult> HandleAsync(
        CustomerInput input, CustomersDbContext db, IEventBus events, CancellationToken cancellationToken)
    {
        var customer = new Customer
        {
            Name = input.Name.Trim(), Email = input.Email?.Trim(), Phone = input.Phone?.Trim(),
            Status = input.Status,
            CustomFields = JsonDocument.Parse(input.CustomFields?.GetRawText() ?? "{}")
        };
        db.Customers.Add(customer);
        await db.SaveChangesAsync(cancellationToken);
        await events.PublishAsync(new CustomerCreatedEvent(customer.TenantId, customer.Id), cancellationToken);
        return Results.Created($"/api/customers/{customer.Id}", CustomerResponse.From(customer));
    }
}
