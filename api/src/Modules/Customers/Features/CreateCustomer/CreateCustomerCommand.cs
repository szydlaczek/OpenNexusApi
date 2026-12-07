using Mediator;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Domain;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Customers.Features.CreateCustomer;

public sealed record CreateCustomerCommand(CustomerInput Input) : PermissionRequest<CustomerResponse>(CustomerPermissions.Create), IHasInput<CustomerInput>;

public sealed class CreateCustomerHandler(CustomersDbContext db, ITenantContext tenant, IEventBus events, ICustomFieldService fields)
    : IRequestHandler<CreateCustomerCommand, CustomerResponse>
{
    public async ValueTask<CustomerResponse> Handle(CreateCustomerCommand request, CancellationToken cancellationToken)
    {
        var input = request.Input;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, CustomerMetadata.EntityType, false, cancellationToken);
        var schema = await fields.LoadAsync(CustomerMetadata.EntityType, cancellationToken);
        var values = schema.PrepareWrite(input.CustomFields);
        var customer = Customer.Create(tenant.RequiredTenantId, input.Name, input.Email, input.Phone, input.Status, values);
        db.Customers.Add(customer);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await events.PublishAsync(new CustomerCreatedEvent(customer.TenantId, customer.Id), cancellationToken);
        return CustomerResponse.From(customer) with { CustomFields = schema.Read(customer.CustomFields) };
    }
}
