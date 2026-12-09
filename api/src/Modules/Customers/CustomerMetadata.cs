using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Platform.Core.Metadata;

namespace OpenNexus.Modules.Customers;

public static class CustomerMetadata
{
    public const string EntityType = "customers.customer";
    public static EntityMetadata Definition => new(EntityType, "customers", "Customer", CustomerPermissions.Read,
        [new("id", "ID", "Guid", true, true, Format: "uuid"), new("name", "Name", "Text", true, MaxLength: 200),
         new("email", "Email", "Text", MaxLength: 320, Format: "email"), new("phone", "Phone", "Text", MaxLength: 50),
         new("status", "Status", "Select", true, Options: ["Lead", "Active", "Inactive"]),
         new("version", "Version", "Integer", true, true),
         new("createdAt", "Created at", "DateTime", true, true, Format: "date-time"), new("updatedAt", "Updated at", "DateTime", true, true, Format: "date-time")]);
}
