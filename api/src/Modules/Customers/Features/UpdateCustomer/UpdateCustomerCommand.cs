using Mediator;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Platform.Application;

namespace OpenNexus.Modules.Customers.Features.UpdateCustomer;

public sealed record UpdateCustomerCommand(Guid Id, CustomerInput Input)
    : PermissionRequest<CustomerResponse?>(CustomerPermissions.Update), IHasInput<CustomerInput>;

public sealed class UpdateCustomerHandler(CustomersDbContext db) : IRequestHandler<UpdateCustomerCommand, CustomerResponse?>
{
    public async ValueTask<CustomerResponse?> Handle(UpdateCustomerCommand request, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.SingleOrDefaultAsync(customer => customer.Id == request.Id, cancellationToken);
        if (customer is null) return null;
        var input = request.Input;
        customer.Update(input.Name, input.Email, input.Phone, input.Status, input.CustomFields);
        await db.SaveChangesAsync(cancellationToken);
        return CustomerResponse.From(customer);
    }
}
