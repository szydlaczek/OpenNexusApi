namespace OpenNexus.Modules.Customers.PublicContracts;

public interface ICustomerLookup
{
    Task<bool> ExistsAsync(Guid customerId, CancellationToken cancellationToken);
}
public static class CustomerReferences
{
    public const string ReadPermission = "customers.read";
}
