namespace OpenNexus.Modules.Customers.PublicContracts;

public interface ICustomerNameSearch
{
    Task<CustomerNames> FindAsync(string term, Guid? after, int take, CancellationToken ct, bool includeTotal = true);
}

public sealed record CustomerName(Guid Id, string Label);
public sealed record CustomerNames(long? Total, IReadOnlyList<CustomerName> Items);
