using OpenNexus.Modules.Activities.Permissions;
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
         new("updatedAt", "Updated at", "DateTime", true, true, Format: "date-time")]);
}
