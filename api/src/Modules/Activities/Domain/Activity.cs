using System.Text.Json;
using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Activities.Domain;

public enum ActivityKind { Task, Note, Call, Meeting }
public enum ActivityStatus { Planned, InProgress, Completed, Cancelled }

public sealed class Activity : TenantEntity, IAggregateRoot
{
    public static IReadOnlyList<string> InitialStatuses { get; } = Array.AsReadOnly(new[] { "Planned", "InProgress" });
    public static IReadOnlyList<StatusTransition> StatusTransitions { get; } = Array.AsReadOnly(new StatusTransition[]
    {
        new("Planned", "InProgress"), new("Planned", "Completed"), new("Planned", "Cancelled"),
        new("InProgress", "Planned"), new("InProgress", "Completed"), new("InProgress", "Cancelled"),
        new("Completed", "Planned"), new("Cancelled", "Planned")
    });
    public static IReadOnlyList<StatusTransition> TaskCompletionTransitions { get; } = Array.AsReadOnly(
        StatusTransitions.Where(t => t.To == nameof(ActivityStatus.Completed)).ToArray());
    public static StatusTransition TaskReopenTransition { get; } = StatusTransitions.Single(t =>
        t.From == nameof(ActivityStatus.Completed) && t.To == nameof(ActivityStatus.Planned));
    private JsonDocument _customFields = JsonDocument.Parse("{}");
    public string Subject { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public ActivityKind Kind { get; private set; }
    public ActivityStatus Status { get; private set; }
    public Guid? CustomerId { get; private set; }
    public Guid? ContactId { get; private set; }
    public DateTimeOffset? DueAt { get; private set; }
    public DateTimeOffset? StartsAt { get; private set; }
    public DateTimeOffset? EndsAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public long Version { get; private set; } = 1;
    public JsonElement CustomFields => _customFields.RootElement.Clone();
    private Activity() { }
    private Activity(Guid tenantId) : base(tenantId) { }

    public static Activity Create(Guid tenantId, string subject, string kind = "Task", string status = "Planned",
        string? description = null, Guid? customerId = null, Guid? contactId = null, DateTimeOffset? dueAt = null,
        DateTimeOffset? startsAt = null, DateTimeOffset? endsAt = null, JsonElement? customFields = null)
    {
        if (!InitialStatuses.Contains(status)) throw Invalid("New activities must start Planned or InProgress.");
        var activity = new Activity(tenantId);
        activity.Configure(subject, kind, status, description, customerId, contactId, dueAt, startsAt, endsAt, customFields);
        return activity;
    }
    public void Update(long expectedVersion, string subject, string kind, string status, string? description,
        Guid? customerId, Guid? contactId, DateTimeOffset? dueAt, DateTimeOffset? startsAt, DateTimeOffset? endsAt, JsonElement? customFields)
    {
        EnsureVersion(expectedVersion);
        Configure(subject, kind, status, description, customerId, contactId, dueAt, startsAt, endsAt, customFields);
        Version++;
    }
    public void UpdateBasics(long expectedVersion, string subject, string? description, DateTimeOffset? dueAt)
    {
        EnsureVersion(expectedVersion);
        var title = DomainRules.Text(subject, 200, "activity_subject");
        if (description is { Length: > 4000 }) throw Invalid("Description cannot exceed 4000 characters.");
        Subject = title;
        Description = description?.Trim();
        DueAt = dueAt?.ToUniversalTime();
        Version++;
    }
    public void CompleteTask(long expectedVersion, DateTimeOffset now)
    {
        EnsureVersion(expectedVersion);
        if (Kind != ActivityKind.Task || !TaskCompletionTransitions.Any(t => t.From == Status.ToString()))
            throw new DomainException("activity_not_completable", "Only a Planned or InProgress task can be completed.");
        Status = ActivityStatus.Completed;
        CompletedAt = now.ToUniversalTime();
        Version++;
    }
    public void ReopenTask(long expectedVersion)
    {
        EnsureVersion(expectedVersion);
        if (Kind != ActivityKind.Task || Status.ToString() != TaskReopenTransition.From)
            throw new DomainException("activity_not_reopenable", "Only a Completed task can be reopened.");
        Status = ActivityStatus.Planned;
        CompletedAt = null;
        Version++;
    }
    public void EnsureVersion(long expectedVersion)
    {
        if (expectedVersion != Version) throw new DomainException("activity_version_conflict", "The activity has changed. Reload it before editing.");
    }
    private void Configure(string subject, string kind, string status, string? description, Guid? customerId,
        Guid? contactId, DateTimeOffset? dueAt, DateTimeOffset? startsAt, DateTimeOffset? endsAt, JsonElement? customFields)
    {
        var title = DomainRules.Text(subject, 200, "activity_subject");
        if (!Enum.TryParse<ActivityKind>(kind, out var parsedKind) || !Enum.IsDefined(parsedKind) || kind != parsedKind.ToString())
            throw Invalid("Kind must be Task, Note, Call or Meeting.");
        if (!Enum.TryParse<ActivityStatus>(status, out var parsedStatus) || !Enum.IsDefined(parsedStatus) || status != parsedStatus.ToString())
            throw Invalid("Status must be Planned, InProgress, Completed or Cancelled.");
        if (parsedStatus != Status && !StatusTransitions.Contains(new StatusTransition(Status.ToString(), parsedStatus.ToString())))
            throw new DomainException("invalid_activity_transition", "Reopen a terminal activity to Planned before moving to another state.");
        if (description is { Length: > 4000 } || customerId is not null && contactId is not null ||
            endsAt is not null && (startsAt is null || endsAt < startsAt))
            throw Invalid("Description, target or scheduled time range is invalid.");
        if (customerId is { } customer) DomainRules.Identifier(customer, "customer_id");
        if (contactId is { } contact) DomainRules.Identifier(contact, "contact_id");
        if (customFields is { } fields && (fields.ValueKind != JsonValueKind.Object || fields.GetRawText().Length > 16384))
            throw Invalid("CustomFields must be an object up to 16384 characters.");
        var json = JsonDocument.Parse(customFields?.GetRawText() ?? "{}");
        var completion = parsedStatus == ActivityStatus.Completed ? CompletedAt ?? DateTimeOffset.UtcNow : (DateTimeOffset?)null;
        Subject = title;
        Kind = parsedKind;
        Status = parsedStatus;
        Description = description?.Trim();
        CustomerId = customerId;
        ContactId = contactId;
        DueAt = dueAt?.ToUniversalTime();
        StartsAt = startsAt?.ToUniversalTime();
        EndsAt = endsAt?.ToUniversalTime();
        CompletedAt = completion;
        _customFields = json;
    }
    private static DomainException Invalid(string message) => new("invalid_activity", message, DomainFailure.InvalidValue);
}
