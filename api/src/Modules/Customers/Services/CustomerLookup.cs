using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Modules.Customers.PublicContracts;

namespace OpenNexus.Modules.Customers.Services;

public sealed class CustomerLookup(CustomersDbContext db) : ICustomerLookup
{
    public Task<bool> ExistsAsync(Guid customerId, CancellationToken cancellationToken) =>
        db.Customers.AnyAsync(customer => customer.Id == customerId, cancellationToken);
}
