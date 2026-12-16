using System.Text.Json;
using OpenNexus.Modules.Activities.Domain;
using OpenNexus.Modules.Contacts.Domain;
using OpenNexus.Platform.Domain;

namespace OpenNexusApi.Tests.Unit;

public sealed class ContactsActivitiesDomainTests
{
    [Fact]
    public void Invalid_or_stale_basic_edits_cannot_partially_change_activity_content()
    {
        var due = DateTimeOffset.UnixEpoch;
        var activity = Activity.Create(Guid.NewGuid(), "Original", description: "Keep", dueAt: due);
        Assert.Throws<DomainException>(() => activity.UpdateBasics(1, "Edited", new string('x', 4001), null));
        Assert.Throws<DomainException>(() => activity.UpdateBasics(1, " ", null, null));
        Assert.Throws<DomainException>(() => activity.UpdateBasics(2, "Stale", null, null));
        Assert.Equal("Original", activity.Subject);
        Assert.Equal("Keep", activity.Description);
        Assert.Equal(due, activity.DueAt);
        Assert.Equal(1, activity.Version);
    }

    [Fact]
    public void Reopen_checks_the_completed_task_version_and_cannot_repeat()
    {
        var task = Activity.Create(Guid.NewGuid(), "Task");
        task.CompleteTask(1, DateTimeOffset.UnixEpoch);
        Assert.Equal("activity_version_conflict", Assert.Throws<DomainException>(() => task.ReopenTask(1)).Code);
        Assert.Equal(DateTimeOffset.UnixEpoch, task.CompletedAt);
        task.ReopenTask(2);
        Assert.Equal("activity_not_reopenable", Assert.Throws<DomainException>(() => task.ReopenTask(3)).Code);
        Assert.Equal(ActivityStatus.Planned, task.Status);
        Assert.Null(task.CompletedAt);
        Assert.Equal(3, task.Version);
    }

    [Fact]
    public void Completing_a_task_checks_version_before_state_and_uses_supplied_utc_instant()
    {
        var task = Activity.Create(Guid.NewGuid(), "Task");
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(2));
        task.CompleteTask(1, now);
        Assert.Equal("activity_version_conflict", Assert.Throws<DomainException>(() => task.CompleteTask(1, now.AddDays(1))).Code);
        Assert.Equal("activity_not_completable", Assert.Throws<DomainException>(() => task.CompleteTask(2, now.AddDays(1))).Code);
        Assert.NotNull(task.CompletedAt);
        Assert.Equal(now.ToUniversalTime(), task.CompletedAt);
        Assert.Equal(TimeSpan.Zero, task.CompletedAt.Value.Offset);
        Assert.Equal(2, task.Version);
    }

    [Fact]
    public void Contact_basic_edits_are_atomic_and_preserve_the_link_and_document()
    {
        using var fields = JsonDocument.Parse("""{"legacy":{"count":3}}""");
        var customer = Guid.NewGuid();
        var contact = Contact.Create(Guid.NewGuid(), "Old", "Name", "old@example.com", "123", "Title", customer, true, fields.RootElement);
        Assert.Throws<DomainException>(() => contact.UpdateBasics(1, "Invalid", "Edit", "bad", null, null, false));
        Assert.Equal(("Old", true, 1L), (contact.FirstName, contact.IsActive, contact.Version));
        contact.UpdateBasics(1, " New ", " Person ", null, null, null, false);
        Assert.Throws<DomainException>(() => contact.UpdateBasics(1, "Stale", "Edit", null, null, null, true));
        Assert.Equal(("New", "Person", false, 2L), (contact.FirstName, contact.LastName, contact.IsActive, contact.Version));
        Assert.Null(contact.Email);
        Assert.Null(contact.Phone);
        Assert.Null(contact.JobTitle);
        Assert.Equal(customer, contact.CustomerId);
        Assert.True(JsonElement.DeepEquals(fields.RootElement, contact.CustomFields));
    }

    [Fact]
    public void Contact_changes_are_atomic_and_versions_protect_edits()
    {
        using var fields = JsonDocument.Parse("{\"source\":\"web\"}");
        var contact = Contact.Create(Guid.NewGuid(), " Ada ", " Lovelace ", customFields: fields.RootElement);
        Assert.Equal("Ada", contact.FirstName);
        Assert.Throws<DomainException>(() => contact.Update(1, "Changed", "Lovelace", "bad-email", null, null, null, true, null));
        Assert.Equal("Ada", contact.FirstName);
        Assert.Equal("web", contact.CustomFields.GetProperty("source").GetString());
        Assert.Equal(1, contact.Version);
        contact.Update(1, "Ada", "Byron", null, null, "Engineer", null, false, null);
        Assert.Equal(2, contact.Version);
        Assert.False(contact.IsActive);
        Assert.Throws<DomainException>(() => contact.Update(1, "Stale", "Edit", null, null, null, null, true, null));
        Assert.Equal("Byron", contact.LastName);
    }

    [Theory]
    [InlineData("", "Name")]
    [InlineData("First", "   ")]
    public void Contact_requires_nonblank_names(string first, string last) =>
        Assert.Throws<DomainException>(() => Contact.Create(Guid.NewGuid(), first, last));

    [Fact]
    public void Contacts_reject_empty_links_and_nonobject_custom_fields()
    {
        Assert.Throws<DomainException>(() => Contact.Create(Guid.NewGuid(), "First", "Last", customerId: Guid.Empty));
        using var array = JsonDocument.Parse("[]");
        Assert.Throws<DomainException>(() => Contact.Create(Guid.NewGuid(), "First", "Last", customFields: array.RootElement));
    }

    [Theory]
    [InlineData("Task")]
    [InlineData("Note")]
    [InlineData("Call")]
    [InlineData("Meeting")]
    public void Activity_kinds_are_supported(string kind) => Assert.Equal(kind, Activity.Create(Guid.NewGuid(), "Subject", kind).Kind.ToString());

    [Theory]
    [InlineData("Completed")]
    [InlineData("Cancelled")]
    [InlineData("1")]
    [InlineData("unknown")]
    public void New_activities_cannot_start_in_invalid_or_terminal_states(string status) =>
        Assert.Throws<DomainException>(() => Activity.Create(Guid.NewGuid(), "Subject", status: status));

    [Fact]
    public void Activity_completion_and_reopening_preserve_server_owned_timestamps()
    {
        var activity = Activity.Create(Guid.NewGuid(), "Call customer", "Call");
        Change(activity, "InProgress", 1);
        var before = DateTimeOffset.UtcNow;
        Change(activity, "Completed", 2);
        Assert.InRange(activity.CompletedAt!.Value, before, DateTimeOffset.UtcNow);
        var completed = activity.CompletedAt;
        Change(activity, "Completed", 3);
        Assert.Equal(completed, activity.CompletedAt);
        Assert.Throws<DomainException>(() => Change(activity, "Cancelled", 4));
        Assert.Equal(4, activity.Version);
        Change(activity, "Planned", 4);
        Assert.Null(activity.CompletedAt);
        Change(activity, "Cancelled", 5);
        Assert.Throws<DomainException>(() => Change(activity, "InProgress", 6));
        Change(activity, "Planned", 6);
        Assert.Throws<DomainException>(() => Change(activity, "Completed", 1));
    }

    [Fact]
    public void Activity_timing_and_targets_are_validated_before_mutation()
    {
        var start = DateTimeOffset.Parse("2026-12-10T10:00:00+02:00");
        var activity = Activity.Create(Guid.NewGuid(), "Meeting", "Meeting", startsAt: start, endsAt: start.AddHours(1), dueAt: start.AddDays(-1));
        Assert.Equal(TimeSpan.Zero, activity.StartsAt!.Value.Offset);
        Assert.Equal(start.ToUniversalTime(), activity.StartsAt);
        Assert.Throws<DomainException>(() => activity.Update(1, "Invalid", "Meeting", "Completed", null, null, null, null, start, start.AddMinutes(-1), null));
        Assert.Equal("Meeting", activity.Subject);
        Assert.Null(activity.CompletedAt);
        Assert.Equal(1, activity.Version);
        Assert.Throws<DomainException>(() => Activity.Create(Guid.NewGuid(), "Both", customerId: Guid.NewGuid(), contactId: Guid.NewGuid()));
        Assert.Throws<DomainException>(() => Activity.Create(Guid.NewGuid(), "No start", endsAt: start));
        Assert.Throws<DomainException>(() => Activity.Create(Guid.NewGuid(), "Empty contact", contactId: Guid.Empty));
        Assert.Throws<DomainException>(() => Activity.Create(Guid.NewGuid(), "Invalid kind", "1"));
    }
    private static void Change(Activity activity, string status, long version) => activity.Update(version, activity.Subject, activity.Kind.ToString(),
        status, activity.Description, activity.CustomerId, activity.ContactId, activity.DueAt, activity.StartsAt, activity.EndsAt, activity.CustomFields);
}
