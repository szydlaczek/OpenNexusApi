using OpenNexus.Modules.Contacts.Permissions;
using OpenNexus.Modules.Customers.PublicContracts;
using OpenNexus.Platform.Core.Metadata;

namespace OpenNexus.Modules.Contacts;

public static class ContactsMetadata
{
    public const string EntityType = "contacts.contact";
    public static EntityMetadata Definition => new(EntityType, "contacts", "Contact", ContactPermissions.Read,
        [new("id", "ID", "Guid", true, true, Format: "uuid"), new("firstName", "First name", "Text", true, MaxLength: 100),
         new("lastName", "Last name", "Text", true, MaxLength: 100), new("email", "Email", "Text", MaxLength: 320, Format: "email"),
         new("phone", "Phone", "Text", MaxLength: 50), new("jobTitle", "Job title", "Text", MaxLength: 100),
         new("customerId", "Customer", "Guid", Format: "uuid"), new("isActive", "Active", "Boolean", true),
         new("version", "Version", "Integer", true, true), new("createdAt", "Created at", "DateTime", true, true, Format: "date-time"),
         new("updatedAt", "Updated at", "DateTime", true, true, Format: "date-time")], Operations);
    private static IReadOnlyList<EntityOperationMetadata> Operations => EntityOperationDefinitions.Crud("/api/contacts",
        ContactPermissions.Read, ContactPermissions.Create, ContactPermissions.Update, ContactPermissions.Delete)
        .Append(new EntityOperationMetadata("update-basic-details", "PUT", "/api/contacts/{id}/basic-details",
            [ContactPermissions.Update], "body.expectedVersion"))
        .Select(operation => operation.Key switch
        {
            "create" or "update" => operation with { ConditionalPermissions = [new("customer-selected", [CustomerReferences.ReadPermission])] },
            "delete" => operation with { Constraints = ["references"] },
            _ => operation
        }).ToArray();
}
