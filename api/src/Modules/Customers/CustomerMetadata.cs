using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Domain;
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
         new("createdAt", "Created at", "DateTime", true, true, Format: "date-time"), new("updatedAt", "Updated at", "DateTime", true, true, Format: "date-time")], Operations);
    private static IReadOnlyList<EntityOperationMetadata> Operations => EntityOperationDefinitions.Crud("/api/customers",
        CustomerPermissions.Read, CustomerPermissions.Create, CustomerPermissions.Update, CustomerPermissions.Delete)
        .Append(new EntityOperationMetadata("update-basic-details", "PUT", "/api/customers/{id}/basic-details",
            [CustomerPermissions.Update], "body.expectedVersion"))
        .Select(operation => operation.Key switch
        {
            "create" => operation with { InitialStatuses = Enum.GetNames<CustomerStatus>() },
            "update" or "update-basic-details" => operation with { AllowedRecordStatuses = Enum.GetNames<CustomerStatus>(), Transitions =
                (from source in Enum.GetNames<CustomerStatus>() from target in Enum.GetNames<CustomerStatus>() where source != target
                 select new OperationTransitionMetadata(source, target)).ToArray() },
            "delete" => operation with { AllowedRecordStatuses = Enum.GetNames<CustomerStatus>(), Constraints = ["references"] },
            _ => operation
        }).ToArray();
}
