using OpenNexus.Modules.Activities.Permissions;
using OpenNexus.Modules.Activities.Domain;
using OpenNexus.Modules.Customers.PublicContracts;
using OpenNexus.Modules.Contacts.PublicContracts;
using OpenNexus.Platform.Core.Metadata;

namespace OpenNexus.Modules.Activities;

public static class ActivitiesMetadata
{
    public const string EntityType = "activities.activity";
    public static EntityMetadata Definition => new(EntityType, "activities", "Activity", ActivityPermissions.Read,
        [new("id", "ID", "Guid", true, true, Format: "uuid"), new("subject", "Subject", "Text", true, MaxLength: 200),
         new("description", "Description", "Text", MaxLength: 4000), new("kind", "Kind", "Select", true, Options: ["Task", "Note", "Call", "Meeting"]),
         new("status", "Status", "Select", true, Options: ["Planned", "InProgress", "Completed", "Cancelled"]),
         new("customerId", "Customer", "Guid", Format: "uuid"), new("contactId", "Contact", "Guid", Format: "uuid"),
         new("dueAt", "Due at", "DateTime", Format: "date-time"), new("startsAt", "Starts at", "DateTime", Format: "date-time"),
         new("endsAt", "Ends at", "DateTime", Format: "date-time"), new("completedAt", "Completed at", "DateTime", ReadOnly: true, Format: "date-time"),
         new("version", "Version", "Integer", true, true), new("createdAt", "Created at", "DateTime", true, true, Format: "date-time"),
         new("updatedAt", "Updated at", "DateTime", true, true, Format: "date-time")], Operations);
    private static IReadOnlyList<EntityOperationMetadata> Operations => EntityOperationDefinitions.Crud("/api/activities",
        ActivityPermissions.Read, ActivityPermissions.Create, ActivityPermissions.Update, ActivityPermissions.Delete)
        .Select(operation => operation.Key switch
        {
            "create" => operation with { InitialStatuses = Activity.InitialStatuses, ConditionalPermissions = ReferencePermissions },
            "update" => operation with { AllowedRecordStatuses = Enum.GetNames<ActivityStatus>(), ConditionalPermissions = ReferencePermissions,
                Transitions = Activity.StatusTransitions.Select(t => new OperationTransitionMetadata(t.From, t.To)).ToArray() },
            _ => operation
        }).Append(new EntityOperationMetadata("search", "POST", "/api/activities/search", [ActivityPermissions.Read]))
        .Append(new EntityOperationMetadata("update-basic-details", "PUT", "/api/activities/{id}/basic-details",
            [ActivityPermissions.Update], "body.expectedVersion", AllowedRecordStatuses: Enum.GetNames<ActivityStatus>()))
        .Append(new EntityOperationMetadata("complete", "POST", "/api/activities/{id}/complete",
            [ActivityPermissions.Update], "body.expectedVersion",
            AllowedRecordStatuses: Activity.TaskCompletionTransitions.Select(t => t.From).ToArray(),
            Transitions: Activity.TaskCompletionTransitions.Select(t => new OperationTransitionMetadata(t.From, t.To)).ToArray(),
            Constraints: ["task-only"]))
        .Append(new EntityOperationMetadata("reopen", "POST", "/api/activities/{id}/reopen",
            [ActivityPermissions.Update], "body.expectedVersion",
            AllowedRecordStatuses: [Activity.TaskReopenTransition.From],
            Transitions: [new(Activity.TaskReopenTransition.From, Activity.TaskReopenTransition.To)],
            Constraints: ["task-only"])).ToArray();
    private static IReadOnlyList<ConditionalOperationPermission> ReferencePermissions =>
        [new("customer-selected", [CustomerReferences.ReadPermission]), new("contact-selected", [ContactReferences.ReadPermission])];
}
