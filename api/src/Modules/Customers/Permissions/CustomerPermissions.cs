using OpenNexus.Modules.Customers.PublicContracts;

namespace OpenNexus.Modules.Customers.Permissions;

public static class CustomerPermissions
{
    public const string Read = CustomerReferences.ReadPermission;
    public const string Create = "customers.create";
    public const string Update = "customers.update";
    public const string Delete = "customers.delete";

    public static readonly IReadOnlyList<string> All = Array.AsReadOnly(new[] { Read, Create, Update, Delete });
}
