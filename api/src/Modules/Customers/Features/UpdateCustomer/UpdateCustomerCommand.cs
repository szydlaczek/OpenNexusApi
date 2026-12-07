using Mediator;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Customers.Features.UpdateCustomer;

public sealed record UpdateCustomerCommand(Guid Id, CustomerInput Input)
    : PermissionRequest<CustomerResponse?>(CustomerPermissions.Update), IHasInput<CustomerInput>;

public sealed class UpdateCustomerHandler(CustomersDbContext db, ITenantContext tenant, ICustomFieldService fields) : IRequestHandler<UpdateCustomerCommand, CustomerResponse?>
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
        var schema = await fields.LoadAsync(CustomerMetadata.EntityType, cancellationToken);
        customer.Update(input.Name, input.Email, input.Phone, input.Status, schema.PrepareWrite(input.CustomFields, customer.CustomFields));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return CustomerResponse.From(customer) with { CustomFields = schema.Read(customer.CustomFields) };
    }
}
