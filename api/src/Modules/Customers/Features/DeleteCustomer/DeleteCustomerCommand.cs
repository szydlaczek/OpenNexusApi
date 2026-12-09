using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.MultiTenancy;

namespace OpenNexus.Modules.Customers.Features.DeleteCustomer;

public sealed record DeleteCustomerCommand(Guid Id, long? ExpectedVersion = null) : PermissionRequest<bool>(CustomerPermissions.Delete);
public sealed class DeleteCustomerHandler(CustomersDbContext db, ITenantContext tenant)
{
    public async ValueTask<bool> Handle(DeleteCustomerCommand request, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var customer = await db.Customers.FromSqlInterpolated($"SELECT * FROM customers.customers WHERE \"Id\" = {request.Id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (customer is null) return false;
        customer.EnsureVersion(request.ExpectedVersion!.Value);
        db.Customers.Remove(customer);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
