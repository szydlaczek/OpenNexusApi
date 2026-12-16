using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Activities.Contracts;
using OpenNexus.Modules.Activities.Features;
using OpenNexus.Modules.Activities.Permissions;
using OpenNexus.Modules.Contacts.Contracts;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Platform.Application;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class ContactsActivitiesApiTests
{
    [Theory]
    [InlineData("Task", "Completed")]
    [InlineData("Note", "Planned")]
    [InlineData("Call", "Cancelled")]
    [InlineData("Meeting", "InProgress")]
    public async Task Basic_activity_edit_preserves_lifecycle_schedule_target_and_fields(string kind, string status)
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        using var editor = fixture.Client(tenant, [ActivityPermissions.Update]);
        var fields = Json("""{"visible":"saved","secret":"hidden","legacy":{"x":1}}""");
        var contact = (await Create(admin, "contacts", new ContactInput("Test", "Person"))).GetProperty("id").GetGuid();
        var start = DateTimeOffset.UnixEpoch;
        var input = new ActivityInput("Old", kind, Description: "Keep until edited", ContactId: contact,
            DueAt: start, StartsAt: start, EndsAt: start.AddHours(1), CustomFields: fields);
        var id = (await Create(admin, "activities", input)).GetProperty("id").GetGuid();
        var url = $"/api/activities/{id}";
        var path = url + "/basic-details";
        (await admin.PutAsJsonAsync(url, new UpdateActivityInput(1, input with { Status = status }))).EnsureSuccessStatusCode();
        foreach (var field in new[]
        {
            new CreateFieldInput("activities.activity", "visible", "Text", new("Visible")),
            new CreateFieldInput("activities.activity", "secret", "Text", new("Secret", ReadPermission: ActivityPermissions.Delete))
        }) (await admin.PostAsJsonAsync("/api/custom-field-definitions", field)).EnsureSuccessStatusCode();

        var original = (await admin.GetFromJsonAsync<ActivityResponse>(url))!;
        Assert.Equal(status == "Completed", original.CompletedAt.HasValue);
        var due = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(2));
        var edit = new UpdateActivityBasicDetailsInput(" New ", " Edited ", due, 2);
        using var result = await editor.PutAsJsonAsync(path, edit);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var response = (await result.Content.ReadFromJsonAsync<ActivityResponse>())!;
        Assert.Equal("saved", response.CustomFields.GetProperty("visible").GetString());
        Assert.False(response.CustomFields.TryGetProperty("secret", out _));
        Assert.Equal(TimeSpan.Zero, response.DueAt!.Value.Offset);

        async Task Verify(string? description, DateTimeOffset? dueAt, long version)
        {
            var stored = (await admin.GetFromJsonAsync<ActivityResponse>(url))!;
            Assert.True(JsonElement.DeepEquals(fields, stored.CustomFields));
            Assert.Equal(original with { Subject = "New", Description = description, DueAt = dueAt, Version = version,
                UpdatedAt = stored.UpdatedAt, CustomFields = stored.CustomFields }, stored);
        }
        await Verify("Edited", due.ToUniversalTime(), 3);
        (await editor.PutAsJsonAsync(path, new UpdateActivityBasicDetailsInput("New", null, null, 3))).EnsureSuccessStatusCode();
        await Verify(null, null, 4);
    }

    [Fact]
    public async Task Activity_basic_details_enforces_access_and_exact_required_shape_without_writes()
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        using var anonymous = fixture.Factory.CreateClient();
        using var reader = fixture.Client(tenant, [ActivityPermissions.Read]);
        using var foreign = fixture.Client(Guid.NewGuid(), [ActivityPermissions.Update]);
        var id = (await Create(admin, "activities", new ActivityInput("Original", Description: "Keep", DueAt: DateTimeOffset.UnixEpoch))).GetProperty("id").GetGuid();
        var url = $"/api/activities/{id}";
        var path = url + "/basic-details";
        var before = await admin.GetFromJsonAsync<JsonElement>(url);
        var input = new UpdateActivityBasicDetailsInput("New", null, null, 1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync(path, input)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync(path, input)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PutAsJsonAsync(path, input)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/activities/{Guid.NewGuid()}/basic-details", input)).StatusCode);
        await InScope(reader, async bus => await Assert.ThrowsAsync<RequestAccessDeniedException>(() =>
            bus.InvokeAsync<ActivityResponse?>(new UpdateActivityBasicDetailsCommand(id, input))));

        var body = new Dictionary<string, object?> { ["subject"] = "New", ["description"] = null, ["dueAt"] = null, ["expectedVersion"] = 1 };
        foreach (var key in body.Keys)
        {
            var missing = new Dictionary<string, object?>(body);
            missing.Remove(key);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(path, missing)).StatusCode);
        }
        foreach (var key in new[] { "kind", "status", "completedAt", "customerId", "contactId", "startsAt", "endsAt", "customFields", "values", "other" })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(path, new Dictionary<string, object?>(body) { [key] = null })).StatusCode);
        foreach (var invalid in new object[] { input with { ExpectedVersion = 0 }, input with { Subject = " " },
            input with { Subject = new string('A', 201) }, input with { Description = new string('B', 4001) },
            new Dictionary<string, object?>(body) { ["dueAt"] = "invalid" }, new Dictionary<string, object?>(body) { ["status"] = "Completed" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(path, invalid)).StatusCode);
        Assert.True(JsonElement.DeepEquals(before, await admin.GetFromJsonAsync<JsonElement>(url)));
        await using var db = fixture.OperationsContext();
        Assert.False(await db.Audit.AnyAsync(e => e.EntityId == id && e.Operation == "Updated"));

        var api = await admin.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var put = api.GetProperty("paths").GetProperty("/api/activities/{id}/basic-details").GetProperty("put");
        var schema = put.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        var dto = api.GetProperty("components").GetProperty("schemas").GetProperty(schema.GetProperty("$ref").GetString()!.Split('/').Last());
        Assert.Equal(body.Keys.Order(), dto.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(body.Keys.Order(), dto.GetProperty("required").EnumerateArray().Select(p => p.GetString()).Order());
    }

    [Fact]
    public async Task Activity_edit_and_completion_at_one_version_commit_only_the_winner()
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var customer = await Customer(client);
        var id = (await Create(client, "activities", new ActivityInput("Original", CustomerId: customer))).GetProperty("id").GetGuid();
        var url = $"/api/activities/{id}";
        var edit = new UpdateActivityBasicDetailsInput("Edited", "New", DateTimeOffset.UnixEpoch, 1);
        var attempts = await Task.WhenAll(client.PutAsJsonAsync(url + "/basic-details", edit),
            client.PostAsJsonAsync(url + "/complete", new CompleteActivityInput(1)));
        Assert.Single(attempts, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(attempts, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(url + "/basic-details", edit)).StatusCode);
        var stored = (await client.GetFromJsonAsync<ActivityResponse>(url))!;
        var edited = attempts[0].IsSuccessStatusCode;
        Assert.Equal(2, stored.Version);
        Assert.Equal(customer, stored.CustomerId);
        Assert.Equal(edited ? "Edited" : "Original", stored.Subject);
        Assert.Equal(edited ? edit.Description : null, stored.Description);
        Assert.Equal(edited ? edit.DueAt : null, stored.DueAt);
        Assert.Equal(edited ? "Planned" : "Completed", stored.Status);
        Assert.Equal(!edited, stored.CompletedAt.HasValue);
        await using var db = fixture.OperationsContext();
        var audit = Assert.Single(await db.Audit.Where(e => e.EntityId == id && e.Operation == "Updated").ToArrayAsync());
        Assert.Single(await db.Outbox.Where(e => e.EventId == audit.Id).ToArrayAsync());
    }
}
