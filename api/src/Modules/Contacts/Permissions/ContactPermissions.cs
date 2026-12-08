using OpenNexus.Modules.Contacts.PublicContracts;

namespace OpenNexus.Modules.Contacts.Permissions;

public static class ContactPermissions
{
    public const string Read = ContactReferences.ReadPermission;
    public const string Create = "contacts.create";
    public const string Update = "contacts.update";
    public const string Delete = "contacts.delete";
    public static readonly string[] All = [Read, Create, Update, Delete];
}
