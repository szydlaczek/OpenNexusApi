using System.Text.Json.Serialization;
using System.Text.Json;
using OpenNexus.Modules.Activities.Domain;

namespace OpenNexus.Modules.Activities.Contracts;

public sealed record ActivityInput(string Subject, string Kind = "Task", string Status = "Planned", string? Description = null,
    Guid? CustomerId = null, Guid? ContactId = null, DateTimeOffset? DueAt = null, DateTimeOffset? StartsAt = null,
    DateTimeOffset? EndsAt = null, JsonElement? CustomFields = null);
public sealed record UpdateActivityInput(long ExpectedVersion, ActivityInput Values);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateActivityBasicDetailsInput(
    [property: JsonRequired] string Subject,
    [property: JsonRequired] string? Description,
    [property: JsonRequired] DateTimeOffset? DueAt,
    [property: JsonRequired] long ExpectedVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CompleteActivityInput([property: JsonRequired] long ExpectedVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReopenActivityInput([property: JsonRequired] long ExpectedVersion);
public sealed record ActivityResponse(Guid Id, string Subject, string Kind, string Status, string? Description, Guid? CustomerId,
    Guid? ContactId, DateTimeOffset? DueAt, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, DateTimeOffset? CompletedAt,
    long Version, JsonElement CustomFields, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static ActivityResponse From(Activity activity, JsonElement fields) => new(activity.Id, activity.Subject, activity.Kind.ToString(),
        activity.Status.ToString(), activity.Description, activity.CustomerId, activity.ContactId, activity.DueAt, activity.StartsAt,
        activity.EndsAt, activity.CompletedAt, activity.Version, fields, activity.CreatedAt, activity.UpdatedAt);
}
