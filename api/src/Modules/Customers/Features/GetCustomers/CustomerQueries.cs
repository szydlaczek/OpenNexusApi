using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Domain;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Metadata;
using System.Text.Json;

namespace OpenNexus.Modules.Customers.Features.GetCustomers;

public sealed record GetCustomerQuery(Guid Id) : PermissionRequest<CustomerResponse?>(CustomerPermissions.Read);
public sealed record ListCustomersQuery(int Page = 1, int PageSize = 20, string? Search = null, string? Status = null,
    string? CustomField = null, string? CustomValue = null)
    : PermissionRequest<PagedResult<CustomerResponse>>(CustomerPermissions.Read), IPagedRequest;

public sealed class ListCustomersValidator : PagedRequestValidator<ListCustomersQuery>
{
    public ListCustomersValidator()
    {
        RuleFor(request => request.Search).MaximumLength(200);
        RuleFor(request => request.Status).Must(status => status is null or "Lead" or "Active" or "Inactive");
        RuleFor(request => request.CustomField).MaximumLength(64).NotEmpty().When(request => request.CustomValue is not null);
        RuleFor(request => request.CustomValue).MaximumLength(4098).NotEmpty().When(request => request.CustomField is not null);
    }
}

public sealed class GetCustomerHandler(CustomersDbContext db, ICustomFieldService fields) : IRequestHandler<GetCustomerQuery, CustomerResponse?>
{
    public async ValueTask<CustomerResponse?> Handle(GetCustomerQuery request, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(customer => customer.Id == request.Id, cancellationToken);
        if (customer is null) return null;
        var schema = await fields.LoadAsync(CustomerMetadata.EntityType, cancellationToken);
        return CustomerResponse.From(customer) with { CustomFields = schema.Read(customer.CustomFields) };
    }
}

public sealed class ListCustomersHandler(CustomersDbContext db, ICustomFieldService fields) : IRequestHandler<ListCustomersQuery, PagedResult<CustomerResponse>>
{
    public async ValueTask<PagedResult<CustomerResponse>> Handle(ListCustomersQuery request, CancellationToken cancellationToken)
    {
        var query = db.Customers.AsNoTracking();
        var schema = await fields.LoadAsync(CustomerMetadata.EntityType, cancellationToken);
        using var filter = request.CustomField is { } key
            ? JsonDocument.Parse(schema.CreateScalarFilter(key, request.CustomValue!).GetRawText()) : null;
        if (filter is not null)
            query = query.Where(customer => EF.Functions.JsonContains(EF.Property<JsonDocument>(customer, "_customFields"), filter));
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            query = query.Where(customer => customer.Name.Contains(term) || customer.Email != null && customer.Email.Contains(term));
        }
        if (request.Status is { } status)
        {
            var value = Enum.Parse<CustomerStatus>(status);
            query = query.Where(customer => customer.Status == value);
        }
        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderBy(customer => customer.Name).ThenBy(customer => customer.Id)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToArrayAsync(cancellationToken);
        return new PagedResult<CustomerResponse>(items.Select(customer => CustomerResponse.From(customer) with
            { CustomFields = schema.Read(customer.CustomFields) }).ToArray(), request.Page, request.PageSize, total);
    }
}
