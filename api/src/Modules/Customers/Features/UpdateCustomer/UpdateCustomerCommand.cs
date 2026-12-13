using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Customers.Features.UpdateCustomer;

public sealed record UpdateCustomerCommand(Guid Id, UpdateCustomerInput Input, bool PreserveCustomFields = false)
    : PermissionRequest<CustomerResponse?>(CustomerPermissions.Update), IHasInput<UpdateCustomerInput>;

public sealed class UpdateCustomerHandler(CustomersDbContext db, ITenantContext tenant, ICustomFieldService fields)
{
    public async ValueTask<CustomerResponse?> Handle(UpdateCustomerCommand request, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, CustomerMetadata.EntityType, false, cancellationToken);
        // Lock this tenant's record so preservation of protected values also survives concurrent edits.
        var customer = await db.Customers.FromSqlInterpolated($"SELECT * FROM customers.customers WHERE \"Id\" = {request.Id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (customer is null) return null;
        var input = request.Input;
        customer.EnsureVersion(input.ExpectedVersion!.Value);
        var schema = await fields.LoadAsync(CustomerMetadata.EntityType, cancellationToken);
        if (request.PreserveCustomFields)
        {
            if (input.CustomFields is not null)
                throw new ValidationException([new ValidationFailure(nameof(input.CustomFields), "Omit customFields when preserveCustomFields is true.")]);
            customer.UpdateBasics(input.ExpectedVersion.Value, input.Name, input.Email, input.Phone, input.Status);
        }
        else
        {
            customer.Update(input.ExpectedVersion.Value, input.Name, input.Email, input.Phone, input.Status,
                schema.PrepareWrite(input.CustomFields, customer.CustomFields));
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return CustomerResponse.From(customer) with { CustomFields = schema.Read(customer.CustomFields) };
    }
}
