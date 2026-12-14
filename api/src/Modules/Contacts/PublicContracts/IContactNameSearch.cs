namespace OpenNexus.Modules.Contacts.PublicContracts;

public interface IContactNameSearch
{
    Task<ContactNames> FindAsync(string term, Guid? after, int take, CancellationToken ct, bool includeTotal = true);
}

public sealed record ContactName(Guid Id, string Label);
public sealed record ContactNames(long? Total, IReadOnlyList<ContactName> Items);
