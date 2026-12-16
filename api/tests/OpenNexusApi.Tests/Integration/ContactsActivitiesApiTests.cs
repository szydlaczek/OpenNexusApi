using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Modules.Activities.Features;
using OpenNexus.Modules.Contacts.Features;
using OpenNexus.Modules.Metadata.Domain;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Persistence;
using Wolverine;
using Npgsql;
using OpenNexus.Modules.Activities.Contracts;
using OpenNexus.Modules.Activities.Domain;
using OpenNexus.Modules.Activities.Permissions;
using OpenNexus.Modules.Contacts.Contracts;
using OpenNexus.Modules.Contacts.Domain;
using OpenNexus.Modules.Contacts.Permissions;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexus.Platform.Core.Contracts;
using OpenNexusApi.Tests.Infrastructure;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class ContactsActivitiesApiTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static IEnumerable<string> All => CustomerPermissions.All.Concat(ContactPermissions.All).Concat(ActivityPermissions.All).Concat(MetadataPermissions.All);
    private static string PathFor(string module) => "/api/" + module;
    private static object Input(string module, string text = "Sample", JsonElement? fields = null) => module == "contacts"
        ? new ContactInput(text, "Example", CustomFields: fields) : new ActivityInput(text, CustomFields: fields);

    [Theory]
    [InlineData("complete")]
    [InlineData("reopen")]
    public async Task Task_action_contract_has_only_required_expected_version(string operation)
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var api = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var action = api.GetProperty("paths").GetProperty("/api/activities/{id}/" + operation).GetProperty("post");
        var schema = action.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        var dto = api.GetProperty("components").GetProperty("schemas").GetProperty(schema.GetProperty("$ref").GetString()!.Split('/').Last());
        Assert.Equal("expectedVersion", Assert.Single(dto.GetProperty("properties").EnumerateObject()).Name);
        Assert.Equal("expectedVersion", Assert.Single(dto.GetProperty("required").EnumerateArray()).GetString());
        foreach (var status in new[] { "200", "400", "401", "403", "404", "409" })
            Assert.True(action.GetProperty("responses").TryGetProperty(status, out _));
    }

    [Theory]
    [InlineData("Planned")]
    [InlineData("InProgress")]
    public async Task Concurrent_completion_and_reopening_each_preserve_target_schedule_and_redacted_fields_once(string status)
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        using var editor = fixture.Client(tenant, [ActivityPermissions.Update]);
        var fields = Json("""{"visible":"saved","secret":"hidden","legacy":{"x":1}}""");
        var due = DateTimeOffset.UnixEpoch;
        var input = new ActivityInput("Keep", Status: status, Description: "Details", CustomerId: await Customer(admin),
            DueAt: due, StartsAt: due, EndsAt: due.AddHours(1), CustomFields: fields);
        var id = (await Create(admin, "activities", input)).GetProperty("id").GetGuid();
        foreach (var field in new[]
        {
            new CreateFieldInput("activities.activity", "visible", "Text", new("Visible")),
            new CreateFieldInput("activities.activity", "secret", "Text", new("Secret", ReadPermission: ActivityPermissions.Delete))
        }) Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/custom-field-definitions", field)).StatusCode);

        var path = $"/api/activities/{id}";
        Task<HttpResponseMessage> Complete(long version) => editor.PostAsJsonAsync(path + "/complete", new CompleteActivityInput(version));
        var start = DateTimeOffset.UtcNow;
        var results = await Task.WhenAll(Complete(1), Complete(1));
        var winner = Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        var response = (await winner.Content.ReadFromJsonAsync<ActivityResponse>())!;
        Assert.InRange(response.CompletedAt!.Value, start, DateTimeOffset.UtcNow);
        Assert.Equal(TimeSpan.Zero, response.CompletedAt.Value.Offset);
        Assert.Equal("saved", response.CustomFields.GetProperty("visible").GetString());
        Assert.False(response.CustomFields.TryGetProperty("secret", out _));
        Assert.Equal(HttpStatusCode.Conflict, (await Complete(1)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Complete(2)).StatusCode);
        var stored = (await admin.GetFromJsonAsync<ActivityResponse>(path))!;
        Assert.Equal(("Completed", 2L), (stored.Status, stored.Version));
        Assert.Equal(response.CompletedAt.Value, stored.CompletedAt!.Value, TimeSpan.FromMicroseconds(1));
        Assert.Equal(input, new ActivityInput(stored.Subject, stored.Kind, status, stored.Description, stored.CustomerId,
            stored.ContactId, stored.DueAt, stored.StartsAt, stored.EndsAt, fields));
        Assert.True(JsonElement.DeepEquals(fields, stored.CustomFields));
        await using var db = fixture.OperationsContext();
        var audit = Assert.Single(await db.Audit.Where(e => e.EntityId == id && e.Operation == "Updated").ToArrayAsync());
        Assert.Single(await db.Outbox.Where(e => e.EventId == audit.Id).ToArrayAsync());

        Task<HttpResponseMessage> Reopen(long version) => editor.PostAsJsonAsync(path + "/reopen", new ReopenActivityInput(version));
        Assert.Equal(HttpStatusCode.Conflict, (await Reopen(1)).StatusCode);
        var attempts = await Task.WhenAll(Reopen(2), Reopen(2));
        var success = Assert.Single(attempts, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(attempts, r => r.StatusCode == HttpStatusCode.Conflict);
        var reopened = (await success.Content.ReadFromJsonAsync<ActivityResponse>())!;
        Assert.Equal(("Planned", 3L), (reopened.Status, reopened.Version));
        Assert.Null(reopened.CompletedAt);
        Assert.True(JsonElement.DeepEquals(response.CustomFields, reopened.CustomFields));
        Assert.Equal(HttpStatusCode.Conflict, (await Reopen(3)).StatusCode);
        var current = (await admin.GetFromJsonAsync<ActivityResponse>(path))!;
        Assert.True(JsonElement.DeepEquals(fields, current.CustomFields));
        Assert.Equal(stored with { Status = "Planned", CompletedAt = null, Version = 3, UpdatedAt = current.UpdatedAt,
            CustomFields = current.CustomFields }, current);
        var change = Assert.Single(await db.Audit.Where(e => e.EntityId == id && e.Operation == "Updated" && e.Id != audit.Id).ToArrayAsync());
        Assert.Single(await db.Outbox.Where(e => e.EventId == change.Id).ToArrayAsync());
    }

    [Fact]
    public async Task Reopening_requires_authorization_and_only_accepts_the_version()
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        using var reader = fixture.Client(tenant, [ActivityPermissions.Read]);
        using var foreign = fixture.Client(Guid.NewGuid(), [ActivityPermissions.Update]);
        using var anonymous = fixture.Factory.CreateClient();
        var id = (await Create(admin, "activities", new ActivityInput("Keep"))).GetProperty("id").GetGuid();
        var url = $"/api/activities/{id}";
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync(url + "/complete", new CompleteActivityInput(1))).StatusCode);
        var path = url + "/reopen";
        var body = new ReopenActivityInput(2);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(path, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(path, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsJsonAsync(path, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync($"/api/activities/{Guid.NewGuid()}/reopen", body)).StatusCode);
        await InScope(reader, async bus => await Assert.ThrowsAsync<RequestAccessDeniedException>(() =>
            bus.InvokeAsync<ActivityResponse?>(new ReopenActivityCommand(id, 2))));
        foreach (var member in new[] { "subject", "kind", "status", "completedAt", "customerId", "contactId", "customFields", "values" })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(path,
                new Dictionary<string, object?> { ["expectedVersion"] = 2, [member] = null })).StatusCode);
        foreach (var invalid in new object[] { new { }, new ReopenActivityInput(0), new { expectedVersion = 2, status = "Planned" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(path, invalid)).StatusCode);
        var stored = (await admin.GetFromJsonAsync<ActivityResponse>(url))!;
        Assert.Equal(("Completed", 2L), (stored.Status, stored.Version));
        Assert.NotNull(stored.CompletedAt);
        await using var db = fixture.OperationsContext();
        Assert.Single(await db.Audit.Where(e => e.EntityId == id && e.Operation == "Updated").ToArrayAsync());
    }

    [Theory]
    [InlineData("Task", "InProgress")]
    [InlineData("Task", "Cancelled")]
    [InlineData("Note", "Completed")]
    [InlineData("Meeting", "Completed")]
    [InlineData("Call", "Completed")]
    public async Task Reopen_rejects_other_kinds_and_states_without_an_update(string kind, string status)
    {
        using var admin = fixture.Client(Guid.NewGuid(), All);
        var input = new ActivityInput("Keep", kind);
        var id = (await Create(admin, "activities", input)).GetProperty("id").GetGuid();
        var url = $"/api/activities/{id}";
        var setup = await admin.PutAsJsonAsync(url, new UpdateActivityInput(1, input with { Status = status }));
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(url + "/reopen", new ReopenActivityInput(2))).StatusCode);
        var stored = (await admin.GetFromJsonAsync<ActivityResponse>(url))!;
        Assert.Equal((kind, status, 2L), (stored.Kind, stored.Status, stored.Version));
        await using var db = fixture.OperationsContext();
        Assert.Single(await db.Audit.Where(e => e.EntityId == id && e.Operation == "Updated").ToArrayAsync());
    }

    [Fact]
    public async Task Completion_rejects_unauthorized_invalid_and_ineligible_requests_without_updates()
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        using var reader = fixture.Client(tenant, [ActivityPermissions.Read]);
        using var foreign = fixture.Client(Guid.NewGuid(), [ActivityPermissions.Update]);
        using var anonymous = fixture.Factory.CreateClient();
        var id = (await Create(admin, "activities", new ActivityInput("Keep"))).GetProperty("id").GetGuid();
        var path = $"/api/activities/{id}/complete";
        var body = new CompleteActivityInput(1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(path, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(path, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsJsonAsync(path, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync($"/api/activities/{Guid.NewGuid()}/complete", body)).StatusCode);
        await InScope(reader, async bus => await Assert.ThrowsAsync<RequestAccessDeniedException>(() =>
            bus.InvokeAsync<ActivityResponse?>(new CompleteActivityCommand(id, 1))));
        foreach (var member in new[] { "subject", "kind", "status", "completedAt", "customerId", "contactId", "customFields", "values" })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(path,
                new Dictionary<string, object?> { ["expectedVersion"] = 1, [member] = null })).StatusCode);
        foreach (var invalid in new object[] { new { }, new CompleteActivityInput(0), new { expectedVersion = 1, customFields = new { } } })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(path, invalid)).StatusCode);
        var unchanged = new List<Guid> { id };
        foreach (var kind in new[] { "Call", "Note", "Meeting" })
        {
            var other = (await Create(admin, "activities", new ActivityInput("Keep", kind))).GetProperty("id").GetGuid();
            unchanged.Add(other);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/activities/{other}/complete", body)).StatusCode);
        }
        await using var db = fixture.OperationsContext();
        Assert.False(await db.Audit.AnyAsync(e => unchanged.Contains(e.EntityId) && e.Operation == "Updated"));
        var url = $"/api/activities/{id}";
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync(url, new UpdateActivityInput(1, new("Keep", Status: "Cancelled")))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(path, new CompleteActivityInput(2))).StatusCode);
        var stored = (await admin.GetFromJsonAsync<ActivityResponse>(url))!;
        Assert.Equal(("Cancelled", 2L), (stored.Status, stored.Version));
        Assert.Null(stored.CompletedAt);
        Assert.Single(await db.Audit.Where(e => e.EntityId == id && e.Operation == "Updated").ToArrayAsync());
    }

    [Fact]
    public async Task Both_modules_and_metadata_are_discovered_and_readiness_checks_all_contexts()
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var modules = await client.GetStringAsync("/api/modules");
        Assert.Contains("contacts", modules);
        Assert.Contains("activities", modules);
        foreach (var entity in new[] { "contacts.contact", "activities.activity" })
            Assert.Equal(entity, (await client.GetFromJsonAsync<EntityMetadataResponse>($"/api/metadata/entities/{entity}"))!.EntityType);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
        var openapi = await client.GetStringAsync("/openapi/v1.json");
        Assert.Contains("/api/contacts", openapi);
        Assert.Contains("/api/activities", openapi);
        using var document = JsonDocument.Parse(openapi);
        var route = document.RootElement.GetProperty("paths").GetProperty("/api/contacts/{id}/basic-details").GetProperty("put");
        Assert.True(route.GetProperty("responses").TryGetProperty("409", out _));
        var schema = route.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        var name = schema.GetProperty("$ref").GetString()!.Split('/').Last();
        var dto = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(name);
        Assert.Equal(new[] { "email", "expectedVersion", "firstName", "isActive", "jobTitle", "lastName", "phone" },
            dto.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "expectedVersion", "firstName", "isActive", "lastName" },
            dto.GetProperty("required").EnumerateArray().Select(p => p.GetString()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Basic_contact_edit_preserves_link_and_all_fields_but_redacts_the_response()
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        var customer = await Customer(admin);
        var fields = Json("""{"visible":"saved","secret":"hidden","legacy":{"x":1}}""");
        var record = await Create(admin, "contacts", new ContactInput("Old", "Name", CustomerId: customer, CustomFields: fields));
        var id = record.GetProperty("id").GetGuid();
        foreach (var field in new[]
        {
            new CreateFieldInput("contacts.contact", "visible", "Text", new("Visible")),
            new CreateFieldInput("contacts.contact", "secret", "Text", new("Secret", ReadPermission: ContactPermissions.Delete))
        }) Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/custom-field-definitions", field)).StatusCode);

        using var editor = fixture.Client(tenant, [ContactPermissions.Update]);
        var path = $"/api/contacts/{id}";
        var input = new UpdateContactBasicDetailsInput("New", "Person", false, 1, "new@example.com", "123", "Lead");
        var response = await editor.PutAsJsonAsync(path + "/basic-details", input);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = (await response.Content.ReadFromJsonAsync<ContactResponse>())!;
        Assert.Equal(("New", "Person", false, "new@example.com", "123", "Lead"),
            (saved.FirstName, saved.LastName, saved.IsActive, saved.Email, saved.Phone, saved.JobTitle));
        Assert.Equal(customer, saved.CustomerId);
        Assert.Equal(record.GetProperty("createdAt").GetDateTimeOffset(), saved.CreatedAt, TimeSpan.FromMicroseconds(1));
        Assert.Equal(2, saved.Version);
        Assert.Equal("saved", saved.CustomFields.GetProperty("visible").GetString());
        Assert.False(saved.CustomFields.TryGetProperty("secret", out _));
        Assert.True(JsonElement.DeepEquals(fields, (await admin.GetFromJsonAsync<ContactResponse>(path))!.CustomFields));

        // A complete replacement still checks the submitted link and replaces writable fields.
        var full = new UpdateContactInput(2, new ContactInput("Full", "Edit", CustomerId: customer));
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PutAsJsonAsync(path, full)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync(path, full)).StatusCode);
        var replaced = (await admin.GetFromJsonAsync<ContactResponse>(path))!;
        Assert.False(replaced.CustomFields.TryGetProperty("visible", out _));
        Assert.Equal(1, replaced.CustomFields.GetProperty("legacy").GetProperty("x").GetInt32());
    }

    [Fact]
    public async Task Basic_contact_edit_rejects_extra_fields_and_unauthorized_or_invalid_updates_without_writes()
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        var id = (await Create(admin, "contacts", Input("contacts"))).GetProperty("id").GetGuid();
        var path = $"/api/contacts/{id}/basic-details";
        var input = new UpdateContactBasicDetailsInput("Other", "Name", true, 1);
        using var anonymous = fixture.Factory.CreateClient();
        using var reader = fixture.Client(tenant, [ContactPermissions.Read]);
        using var foreign = fixture.Client(Guid.NewGuid(), [ContactPermissions.Update]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync(path, input)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync(path, input)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PutAsJsonAsync(path, input)).StatusCode);
        foreach (var invalid in new object[]
        {
            input with { ExpectedVersion = 0 }, input with { FirstName = "" }, input with { Email = "bad" },
            new { firstName = "Other", lastName = "Name", isActive = true },
            new { firstName = "Other", lastName = "Name", expectedVersion = 1 },
            new { firstName = "Other", lastName = "Name", isActive = true, expectedVersion = 1, customFields = (object?)null },
            new { firstName = "Other", lastName = "Name", isActive = true, expectedVersion = 1, customFields = new { } },
            new { firstName = "Other", lastName = "Name", isActive = true, expectedVersion = 1, customerId = (Guid?)null },
            new { firstName = "Other", lastName = "Name", isActive = true, expectedVersion = 1, customerId = Guid.NewGuid() },
            new { firstName = "Other", lastName = "Name", isActive = true, expectedVersion = 1, tenantId = tenant }
        }) Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(path, invalid)).StatusCode);

        await InScope(admin, async bus =>
        {
            var invalid = new UpdateContactInput(1, new ContactInput("Other", "Name", CustomFields: Json("{}")));
            await Assert.ThrowsAsync<ValidationException>(() =>
                bus.InvokeAsync<ContactResponse?>(new UpdateContactCommand(id, invalid, BasicDetailsOnly: true)));
        });
        await using var db = fixture.ContactsContext(tenant);
        Assert.Equal(1, (await db.Contacts.SingleAsync(c => c.Id == id)).Version);
        await using var operations = fixture.OperationsContext();
        Assert.Single(await operations.Audit.Where(a => a.EntityId == id).ToArrayAsync());
    }

    [Fact]
    public async Task Basic_and_full_contact_edits_commit_only_the_winner_and_its_evidence()
    {
        using var admin = fixture.Client(Guid.NewGuid(), All);
        var customer = await Customer(admin);
        var created = await Create(admin, "contacts", new ContactInput("Old", "Name", CustomerId: customer, CustomFields: Json("""{"value":"old"}""")));
        var id = created.GetProperty("id").GetGuid();
        var path = $"/api/contacts/{id}";
        var basic = new UpdateContactBasicDetailsInput("Basic", "Edit", false, 1);
        var full = new UpdateContactInput(1, new ContactInput("Full", "Edit", CustomFields: Json("""{"value":"new"}""")));
        var results = await Task.WhenAll(admin.PutAsJsonAsync(path, full), admin.PutAsJsonAsync(path + "/basic-details", basic));
        var winner = Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync(path + "/basic-details", basic)).StatusCode);
        var stored = (await admin.GetFromJsonAsync<ContactResponse>(path))!;
        Assert.Equal(2, stored.Version);
        Assert.Equal((await winner.Content.ReadFromJsonAsync<ContactResponse>())!.FirstName, stored.FirstName);
        var basicWon = results[1].IsSuccessStatusCode;
        Assert.Equal(basicWon ? "Basic" : "Full", stored.FirstName);
        Assert.Equal(basicWon ? customer : (Guid?)null, stored.CustomerId);
        Assert.Equal(basicWon ? "old" : "new", stored.CustomFields.GetProperty("value").GetString());
        await using var db = fixture.OperationsContext();
        var audit = await db.Audit.Where(e => e.EntityId == id && e.Operation == "Updated").Select(e => e.Id).ToArrayAsync();
        Assert.Single(audit);
        Assert.Single(await db.Outbox.Where(e => audit.Contains(e.EventId)).ToArrayAsync());
    }

    [Theory]
    [InlineData("contacts")]
    [InlineData("activities")]
    public async Task Crud_pagination_and_versions_work(string module)
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var created = await Create(client, module, Input(module, "Find me", Json("{\"source\":\"web\"}")));
        var path = $"{PathFor(module)}/{created.GetProperty("id").GetGuid()}";
        Assert.Equal(1, created.GetProperty("version").GetInt64());
        Assert.Equal("web", created.GetProperty("customFields").GetProperty("source").GetString());
        var list = await client.GetFromJsonAsync<JsonElement>($"{PathFor(module)}?pageSize=1&search=Find%20me");
        Assert.Equal(1, list.GetProperty("totalCount").GetInt32());
        Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>($"{PathFor(module)}?page=2&pageSize=1")).GetProperty("items").EnumerateArray());
        var updated = await client.PutAsJsonAsync(path, new { expectedVersion = 1, values = Input(module, "Renamed") });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(2, (await updated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(path, new { expectedVersion = 1, values = Input(module) })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync(path + "?expectedVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(path + "?expectedVersion=2")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
    }

    [Theory]
    [InlineData("contacts")]
    [InlineData("activities")]
    public async Task Authentication_and_every_operation_permission_are_required(string module)
    {
        using var anonymous = fixture.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(PathFor(module))).StatusCode);
        using var reader = fixture.Client(Guid.NewGuid(), [module + ".read"]);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(PathFor(module))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(PathFor(module), Input(module))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{PathFor(module)}/{Guid.NewGuid()}", new { expectedVersion = 1, values = Input(module) })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{PathFor(module)}/{Guid.NewGuid()}?expectedVersion=1")).StatusCode);
        using var noRead = fixture.Client(Guid.NewGuid(), [module + ".create"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.GetAsync(PathFor(module))).StatusCode);
    }

    [Theory]
    [InlineData("contacts")]
    [InlineData("activities")]
    public async Task Tenant_isolation_applies_to_lists_and_all_record_operations(string module)
    {
        using var owner = fixture.Client(Guid.NewGuid(), All);
        using var other = fixture.Client(Guid.NewGuid(), All);
        var record = await Create(owner, module, Input(module, "Private"));
        var path = $"{PathFor(module)}/{record.GetProperty("id").GetGuid()}";
        var list = await other.GetFromJsonAsync<JsonElement>(PathFor(module));
        Assert.Equal(0, list.GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(path, new { expectedVersion = 1, values = Input(module, "Hijack") })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(path + "?expectedVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync(path)).StatusCode);
    }

    [Theory]
    [InlineData("contacts")]
    [InlineData("activities")]
    public async Task Input_cannot_override_tenant_version_or_audit_fields(string module)
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        var response = await client.PostAsJsonAsync(PathFor(module), new
        {
            firstName = "Trusted", lastName = "Input", subject = "Trusted input", tenantId = Guid.NewGuid(), id = Guid.NewGuid(),
            version = 99, createdAt = "2000-01-01T00:00:00Z", completedAt = "2000-01-01T00:00:00Z"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var record = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, record.GetProperty("version").GetInt64());
        Assert.True(record.GetProperty("createdAt").GetDateTimeOffset().Year > 2000);
        if (module == "contacts")
        {
            await using var db = fixture.ContactsContext(tenant);
            Assert.Equal(tenant, (await db.Contacts.SingleAsync()).TenantId);
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, record.GetProperty("completedAt").ValueKind);
            await using var db = fixture.ActivitiesContext(tenant);
            Assert.Equal(tenant, (await db.Activities.SingleAsync()).TenantId);
        }
    }

    [Theory]
    [InlineData("contacts")]
    [InlineData("activities")]
    public async Task Invalid_input_and_query_limits_return_400_without_writes(string module)
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        foreach (var input in new[] { Input(module, ""), Input(module, "Valid", Json("[]")) })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(PathFor(module), input)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(PathFor(module) + "?page=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(PathFor(module) + "?pageSize=101")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(PathFor(module) + "?customField=missing")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{PathFor(module)}/{Guid.NewGuid()}", new { expectedVersion = 0, values = Input(module) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{PathFor(module)}/{Guid.NewGuid()}", new { expectedVersion = 1, values = (object?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync($"{PathFor(module)}/{Guid.NewGuid()}?expectedVersion=0")).StatusCode);
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>(PathFor(module))).GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Links_are_validated_and_referenced_records_cannot_be_deleted()
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var customer = await Customer(client);
        var contact = await Create(client, "contacts", new ContactInput("Ada", "Lovelace", CustomerId: customer));
        var contactId = contact.GetProperty("id").GetGuid();
        var call = await Create(client, "activities", new ActivityInput("Customer call", "Call", CustomerId: customer));
        var meeting = await Create(client, "activities", new ActivityInput("Contact meeting", "Meeting", ContactId: contactId));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/activities", new ActivityInput("Both", CustomerId: customer, ContactId: contactId))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/contacts", new ContactInput("Unknown", "Customer", CustomerId: Guid.NewGuid()))).StatusCode);
        using var noRelatedRead = fixture.Client(Guid.NewGuid(), ContactPermissions.All.Concat(ActivityPermissions.All));
        Assert.Equal(HttpStatusCode.Forbidden, (await noRelatedRead.PostAsJsonAsync("/api/contacts", new ContactInput("Denied", "Link", CustomerId: customer))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRelatedRead.PostAsJsonAsync("/api/activities", new ActivityInput("Denied", CustomerId: customer))).StatusCode);
        using var noContactRead = fixture.Client(Guid.NewGuid(), ActivityPermissions.All);
        Assert.Equal(HttpStatusCode.Forbidden, (await noContactRead.PostAsJsonAsync("/api/activities", new ActivityInput("Denied", ContactId: contactId))).StatusCode);
        using var otherTenant = fixture.Client(Guid.NewGuid(), All);
        Assert.Equal(HttpStatusCode.BadRequest, (await otherTenant.PostAsJsonAsync("/api/contacts", new ContactInput("Foreign", "Link", CustomerId: customer))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await otherTenant.PostAsJsonAsync("/api/activities", new ActivityInput("Foreign", CustomerId: customer))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await otherTenant.PostAsJsonAsync("/api/activities", new ActivityInput("Foreign", ContactId: contactId))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/customers/{customer}?expectedVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/contacts/{contactId}?expectedVersion=1")).StatusCode);
        foreach (var activity in new[] { call, meeting })
            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/activities/{activity.GetProperty("id").GetGuid()}?expectedVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/contacts/{contactId}?expectedVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/customers/{customer}?expectedVersion=1")).StatusCode);
    }

    [Fact]
    public async Task Contact_and_activity_filters_and_activity_lifecycle_are_persisted()
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var customer = await Customer(client);
        await Create(client, "contacts", new ContactInput("Ada", "Lovelace", CustomerId: customer, IsActive: false));
        var contacts = await client.GetFromJsonAsync<PagedResult<ContactResponse>>($"/api/contacts?customerId={customer}&isActive=false&search=Ada%20Lovelace");
        Assert.Equal(1, contacts!.TotalCount);
        Assert.Empty((await client.GetFromJsonAsync<PagedResult<ContactResponse>>("/api/contacts?isActive=true"))!.Items);
        var start = DateTimeOffset.Parse("2026-12-10T10:00:00+02:00");
        var input = new ActivityInput("Scheduled meeting", "Meeting", CustomerId: customer, DueAt: start, StartsAt: start, EndsAt: start.AddHours(1));
        var activity = await Create(client, "activities", input);
        Assert.Equal(TimeSpan.Zero, activity.GetProperty("startsAt").GetDateTimeOffset().Offset);
        var activityId = activity.GetProperty("id").GetGuid();
        var list = await client.GetFromJsonAsync<PagedResult<ActivityResponse>>($"/api/activities?customerId={customer}&kind=Meeting&status=Planned&dueBefore=2026-12-11T00:00:00Z&search=Scheduled");
        Assert.Equal(1, list!.TotalCount);
        Assert.Empty((await client.GetFromJsonAsync<PagedResult<ActivityResponse>>("/api/activities?kind=Call"))!.Items);
        var completed = await client.PutAsJsonAsync($"/api/activities/{activityId}", new UpdateActivityInput(1, input with { Status = "Completed" }));
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.NotNull((await completed.Content.ReadFromJsonAsync<ActivityResponse>())!.CompletedAt);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/activities/{activityId}", new UpdateActivityInput(2, input with { Status = "Cancelled" }))).StatusCode);
        var reopened = await client.PutAsJsonAsync($"/api/activities/{activityId}", new UpdateActivityInput(2, input));
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        Assert.Null((await reopened.Content.ReadFromJsonAsync<ActivityResponse>())!.CompletedAt);
        foreach (var invalid in new[] { input with { Kind = "Unknown" }, input with { EndsAt = start.AddDays(-1) }, input with { StartsAt = null }, input with { Status = "Completed" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/activities", invalid)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/activities?kind=Unknown")).StatusCode);
    }

    [Theory]
    [InlineData("contacts", "contacts.contact")]
    [InlineData("activities", "activities.activity")]
    public async Task Custom_fields_validate_redact_preserve_and_filter_for_each_module(string module, string entityType)
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        foreach (var definition in new[]
        {
            new CreateFieldInput(entityType, "score", "Integer", new("Score", Required: true, Minimum: 1, Maximum: 5)),
            new CreateFieldInput(entityType, "secret", "Text", new("Secret", ReadPermission: module + ".delete"))
        }) Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/custom-field-definitions", definition)).StatusCode);
        var record = await Create(admin, module, Input(module, "With fields", Json("{\"score\":3,\"secret\":\"preserve\"}")));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(PathFor(module), Input(module))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(PathFor(module), Input(module, "Invalid", Json("{\"score\":\"bad\"}")))).StatusCode);
        using var staff = fixture.Client(tenant, [module + ".read", module + ".create", module + ".update"]);
        var metadata = (await staff.GetFromJsonAsync<EntityMetadataResponse>($"/api/metadata/entities/{entityType}"))!;
        Assert.Equal("score", Assert.Single(metadata.CustomFields).Key);
        var path = $"{PathFor(module)}/{record.GetProperty("id").GetGuid()}";
        Assert.False((await staff.GetFromJsonAsync<JsonElement>(path)).GetProperty("customFields").TryGetProperty("secret", out _));
        var list = await staff.GetFromJsonAsync<JsonElement>(PathFor(module));
        Assert.False(list.GetProperty("items")[0].GetProperty("customFields").TryGetProperty("secret", out _));
        var updated = await staff.PutAsJsonAsync(path, new { expectedVersion = 1, values = Input(module, "Updated", Json("{\"score\":4}")) });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.False((await updated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customFields").TryGetProperty("secret", out _));
        Assert.Equal("preserve", (await admin.GetFromJsonAsync<JsonElement>(path)).GetProperty("customFields").GetProperty("secret").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PutAsJsonAsync(path, new { expectedVersion = 2, values = Input(module, "Denied", Json("{\"score\":4,\"secret\":null}")) })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync(PathFor(module) + "?customField=secret&customValue=%22preserve%22")).StatusCode);
        Assert.Equal(1, (await staff.GetFromJsonAsync<JsonElement>(PathFor(module) + "?customField=score&customValue=4")).GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.Created, (await staff.PostAsJsonAsync(PathFor(module), Input(module, "Staff create", Json("{\"score\":2}")))).StatusCode);
    }

    [Theory]
    [InlineData("contacts")]
    [InlineData("activities")]
    public async Task Concurrent_edits_return_one_success_and_one_conflict(string module)
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var record = await Create(client, module, Input(module));
        var path = $"{PathFor(module)}/{record.GetProperty("id").GetGuid()}";
        var results = await Task.WhenAll(client.PutAsJsonAsync(path, new { expectedVersion = 1, values = Input(module, "First") }),
            client.PutAsJsonAsync(path, new { expectedVersion = 1, values = Input(module, "Second") }));
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task PostgreSQL_composite_foreign_keys_independently_reject_foreign_targets()
    {
        var ownerTenant = Guid.NewGuid();
        using var owner = fixture.Client(ownerTenant, All);
        var customer = await Customer(owner);
        var contact = await Create(owner, "contacts", new ContactInput("Private", "Contact"));
        var foreignTenant = Guid.NewGuid();
        await using (var db = fixture.ContactsContext(foreignTenant))
        {
            db.Contacts.Add(Contact.Create(foreignTenant, "Foreign", "Customer", customerId: customer));
            var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal("23503", Assert.IsType<PostgresException>(failure.InnerException).SqlState);
        }
        foreach (var useContact in new[] { false, true })
        {
            await using var db = fixture.ActivitiesContext(foreignTenant);
            db.Activities.Add(Activity.Create(foreignTenant, "Foreign target", customerId: useContact ? null : customer,
                contactId: useContact ? contact.GetProperty("id").GetGuid() : null));
            var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal("23503", Assert.IsType<PostgresException>(failure.InnerException).SqlState);
        }
    }

    [Theory]
    [InlineData("contacts", false)]
    [InlineData("contacts", true)]
    [InlineData("activities", false)]
    [InlineData("activities", true)]
    public async Task Persistence_rejects_cross_tenant_inserts_and_detached_spoofed_writes(string module, bool delete)
    {
        var ownerTenant = Guid.NewGuid();
        using var owner = fixture.Client(ownerTenant, All);
        var record = await Create(owner, module, Input(module, "Owner record"));
        var id = record.GetProperty("id").GetGuid();
        var attackerTenant = Guid.NewGuid();
        if (module == "contacts")
        {
            await using var db = fixture.ContactsContext(attackerTenant);
            var spoof = Contact.Create(attackerTenant, "Hijack", "Attempt");
            db.Entry(spoof).Property(entity => entity.Id).CurrentValue = id;
            if (delete) db.Remove(spoof); else db.Update(spoof);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();
            db.Contacts.Add(Contact.Create(ownerTenant, "Foreign", "Insert"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        else
        {
            await using var db = fixture.ActivitiesContext(attackerTenant);
            var spoof = Activity.Create(attackerTenant, "Hijack");
            db.Entry(spoof).Property(entity => entity.Id).CurrentValue = id;
            if (delete) db.Remove(spoof); else db.Update(spoof);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();
            db.Activities.Add(Activity.Create(ownerTenant, "Foreign insert"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"{PathFor(module)}/{id}")).StatusCode);
    }

    [Theory]
    [InlineData("contacts")]
    [InlineData("activities")]
    public async Task Direct_Wolverine_invocations_require_access_and_validate_before_writes(string module)
    {
        var tenant = Guid.NewGuid();
        using var token = fixture.Client(tenant, All);
        await InScope(token, async bus =>
        {
            if (module == "contacts")
                await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<ContactResponse>(new CreateContactCommand(new("", "Invalid"))));
            else
                await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<ActivityResponse>(new CreateActivityCommand(new(""))));
        });
        using var reader = fixture.Client(tenant, [module + ".read"]);
        await InScope(reader, async bus =>
        {
            if (module == "contacts")
                await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<ContactResponse>(new CreateContactCommand(new("", "Invalid"))));
            else
                await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<ActivityResponse>(new CreateActivityCommand(new(""))));
        });
        await using var contacts = fixture.ContactsContext(tenant);
        await using var activities = fixture.ActivitiesContext(tenant);
        Assert.Empty(contacts.Contacts);
        Assert.Empty(activities.Activities);
    }

    [Theory]
    [InlineData("contacts", "contacts.contact")]
    [InlineData("activities", "activities.activity")]
    public async Task Writes_wait_for_schema_changes_and_validate_the_committed_definitions(string module, string entityType)
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        await using var db = fixture.MetadataContext(tenant);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await EntitySchemaLocks.AcquireAsync(db, tenant, entityType, true, default);
        db.Fields.Add(CustomFieldDefinition.Create(tenant, entityType, "required_value", CustomFieldType.Text, new("Required", true)));
        await db.SaveChangesAsync();
        var pending = client.PostAsJsonAsync(PathFor(module), Input(module));
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var waiting = false;
        while (elapsed.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (await db.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname=current_database())").SingleAsync() > 0)
            { waiting = true; break; }
            await Task.Delay(25);
        }
        Assert.True(waiting, "The module write must acquire the shared entity schema lock.");
        Assert.False(pending.IsCompleted);
        await transaction.CommitAsync();
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Contains("CustomFields.required_value", await result.Content.ReadAsStringAsync());
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>(PathFor(module))).GetProperty("totalCount").GetInt32());
    }

    private async Task InScope(HttpClient token, Func<IMessageBus, Task> action)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers.Authorization = token.DefaultRequestHeaders.Authorization!.ToString();
        accessor.HttpContext = context;
        try
        {
            var authentication = await context.AuthenticateAsync("Bearer");
            Assert.True(authentication.Succeeded);
            context.User = authentication.Principal!;
            await action(scope.ServiceProvider.GetRequiredService<IMessageBus>());
        }
        finally { accessor.HttpContext = previous; }
    }

    private static async Task<JsonElement> Create(HttpClient client, string module, object input)
    {
        var response = await client.PostAsJsonAsync(PathFor(module), input);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var record = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal($"{PathFor(module)}/{record.GetProperty("id").GetGuid()}", response.Headers.Location!.ToString());
        return record;
    }
    private static async Task<Guid> Customer(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/customers", new CustomerInput("Customer"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CustomerResponse>())!.Id;
    }
    private static JsonElement Json(string value) { using var document = JsonDocument.Parse(value); return document.RootElement.Clone(); }
}
