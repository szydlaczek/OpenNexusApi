using Mediator;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Platform.Application;

namespace OpenNexus.Modules.Customers.Features.DeleteCustomer;

public sealed record DeleteCustomerCommand(Guid Id) : PermissionRequest<bool>(CustomerPermissions.Delete);
public sealed class DeleteCustomerHandler(CustomersDbContext db) : IRequestHandler<DeleteCustomerCommand, bool>
{
    public async ValueTask<bool> Handle(DeleteCustomerCommand request, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.SingleOrDefaultAsync(customer => customer.Id == request.Id, cancellationToken);
        if (customer is null) return false;
        db.Customers.Remove(customer);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
