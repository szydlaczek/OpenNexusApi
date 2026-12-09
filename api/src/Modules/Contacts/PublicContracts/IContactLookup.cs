namespace OpenNexus.Modules.Contacts.PublicContracts;

public interface IContactLookup
{
    Task<bool> ExistsAsync(Guid contactId, CancellationToken cancellationToken);
    Task<ContactReference?> FindAsync(Guid contactId, CancellationToken cancellationToken);
}
public sealed record ContactReference(Guid Id, Guid? CustomerId);
public static class ContactReferences
{
    public const string ReadPermission = "contacts.read";
}
