namespace OpenNexus.Modules.Contacts.PublicContracts;

public interface IContactLookup
{
    Task<bool> ExistsAsync(Guid contactId, CancellationToken cancellationToken);
}
public static class ContactReferences
{
    public const string ReadPermission = "contacts.read";
}
