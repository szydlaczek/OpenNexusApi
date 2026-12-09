using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Domain;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Persistence;
using OpenNexusApi.Tests.Infrastructure;

namespace OpenNexusApi.Tests.Integration;

public sealed class CustomFieldsApiTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private const string Definitions = "/api/custom-field-definitions";
    private const string Metadata = "/api/metadata/entities/customers.customer";
    private static IEnumerable<string> All => CustomerPermissions.All.Concat(MetadataPermissions.All);

    [Fact]
    public async Task Definition_lifecycle_reserves_keys_and_detects_stale_versions()
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var field = await Define(client, "nip", configuration: new("Tax number", MaxLength: 10));
        Assert.Equal(1, field.Version);
        var metadata = (await client.GetFromJsonAsync<EntityMetadataResponse>(Metadata))!;
        Assert.True(metadata.IsSchemaConfigured);
        Assert.Contains(metadata.Fields, field => field.Key == "status" && field.Options!.Contains("Lead"));
        Assert.Equal("nip", Assert.Single(metadata.CustomFields).Key);
        Assert.True(Assert.Single(metadata.CustomFields).CanWrite);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Definitions,
            new CreateFieldInput(CustomerMetadata.EntityType, "nip", "Text", new("Duplicate")))).StatusCode);
        var update = new UpdateFieldInput(1, field.Configuration with { Label = "VAT number" });
        var updated = await client.PutAsJsonAsync($"{Definitions}/{field.Id}", update);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(2, (await updated.Content.ReadFromJsonAsync<FieldDefinitionResponse>())!.Version);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Definitions}/{field.Id}", update)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Definitions}/{field.Id}?expectedVersion=2")).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<EntityMetadataResponse>(Metadata))!.CustomFields);
        Assert.True((await client.GetFromJsonAsync<EntityMetadataResponse>(Metadata))!.IsSchemaConfigured);
        Assert.Empty((await client.GetFromJsonAsync<PagedResult<FieldDefinitionResponse>>($"{Definitions}?entityType=customers.customer"))!.Items);
        Assert.False(Assert.Single((await client.GetFromJsonAsync<PagedResult<FieldDefinitionResponse>>(
            $"{Definitions}?entityType=customers.customer&includeArchived=true"))!.Items).IsActive);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Definitions,
            new CreateFieldInput(CustomerMetadata.EntityType, "nip", "Text", new("Reserved")))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Definitions}/{field.Id}", new UpdateFieldInput(3, field.Configuration))).StatusCode);
    }

    [Fact]
    public async Task Invalid_definitions_and_missing_permissions_are_rejected()
    {
        using var anonymous = fixture.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Metadata)).StatusCode);
        using var reader = fixture.Client(Guid.NewGuid(), [CustomerPermissions.Read]);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(Metadata)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"{Definitions}?entityType=customers.customer")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Definitions,
            new CreateFieldInput(CustomerMetadata.EntityType, "nip", "Text", new("NIP")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{Definitions}/{Guid.NewGuid()}", new UpdateFieldInput(1, new("X")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Definitions}/{Guid.NewGuid()}?expectedVersion=1")).StatusCode);
        using var admin = fixture.Client(Guid.NewGuid(), All);
        foreach (var input in new[]
        {
            new CreateFieldInput("unregistered.entity", "nip", "Text", new("NIP")),
            new CreateFieldInput(CustomerMetadata.EntityType, "name", "Text", new("Built-in")),
            new CreateFieldInput(CustomerMetadata.EntityType, "bad.key", "Text", new("Invalid key")),
            new CreateFieldInput(CustomerMetadata.EntityType, "nip", "1", new("Invalid type")),
            new CreateFieldInput(CustomerMetadata.EntityType, "nip", "Select", new("No choices")),
            new CreateFieldInput(CustomerMetadata.EntityType, "nip", "Text", new("Unknown permission", ReadPermission: "unregistered.read"))
        }) Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(Definitions, input)).StatusCode);
        using var limited = fixture.Client(Guid.NewGuid(), MetadataPermissions.All);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.PostAsJsonAsync(Definitions,
            new CreateFieldInput(CustomerMetadata.EntityType, "nip", "Text", new("NIP", ReadPermission: CustomerPermissions.Read)))).StatusCode);
        Assert.Empty((await limited.GetFromJsonAsync<EntitySummaryResponse[]>("/api/metadata/entities"))!);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.GetAsync(Metadata)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/metadata/entities/unregistered.entity")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"{Definitions}?entityType=customers.customer&pageSize=101")).StatusCode);
    }

    [Fact]
    public async Task Customer_validation_is_atomic_and_rejects_missing_unknown_duplicate_and_invalid_values()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        await Define(client, "nip", configuration: new("NIP", Required: true, MaxLength: 10));
        await Define(client, "employees", "Integer", new("Employees", Minimum: 0, Maximum: 100));
        var saved = await CreateCustomer(client, "Valid", "{\"nip\":\"123\",\"employees\":12}");
        foreach (var json in new[] { "{}", "{\"nip\":null}", "{\"nip\":\"12345678901\"}", "{\"nip\":\"123\",\"employees\":-1}",
                     "{\"nip\":\"123\",\"employees\":1.5}", "{\"nip\":\"123\",\"extra\":true}", "{\"nip\":\"123\",\"nip\":\"456\"}" })
        {
            var input = new CustomerInput("Invalid", CustomFields: Json(json));
            var create = await client.PostAsJsonAsync("/api/customers", input);
            Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
            Assert.Contains("CustomFields", await create.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/customers/{saved.Id}", new UpdateCustomerInput(input.Name, CustomFields: input.CustomFields, ExpectedVersion: saved.Version))).StatusCode);
        }
        await using var db = fixture.DbContext(tenant);
        var entity = await db.Customers.SingleAsync();
        Assert.Equal("Valid", entity.Name);
        Assert.Equal(12, entity.CustomFields.GetProperty("employees").GetInt32());
    }

    [Fact]
    public async Task Legacy_adoption_and_archiving_preserve_values_without_allowing_new_unknown_values()
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var customer = await CreateCustomer(client, "Legacy", "{\"old_key\":\"historical\"}");
        var field = await Define(client, "nip");
        var update = await client.PutAsJsonAsync($"/api/customers/{customer.Id}", new UpdateCustomerInput("Adopted", ExpectedVersion: customer.Version, CustomFields: Json("{\"nip\":\"123\"}")));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal("historical", (await update.Content.ReadFromJsonAsync<CustomerResponse>())!.CustomFields.GetProperty("old_key").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/customers/{customer.Id}",
            new UpdateCustomerInput("Change legacy", ExpectedVersion: 2, CustomFields: Json("{\"old_key\":\"changed\"}")))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Definitions}/{field.Id}?expectedVersion=1")).StatusCode);
        update = await client.PutAsJsonAsync($"/api/customers/{customer.Id}", new UpdateCustomerInput("Still here", ExpectedVersion: 2));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var values = (await update.Content.ReadFromJsonAsync<CustomerResponse>())!.CustomFields;
        Assert.Equal("123", values.GetProperty("nip").GetString());
        Assert.Equal("historical", values.GetProperty("old_key").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/customers",
            new CustomerInput("Archived", CustomFields: Json("{\"nip\":\"new\"}")))).StatusCode);
    }

    [Fact]
    public async Task Field_permissions_redact_all_responses_preserve_values_and_block_inference()
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        await Define(admin, "secret", configuration: new("Secret", ReadPermission: CustomerPermissions.Delete));
        await Define(admin, "read_only", configuration: new("Protected", WritePermission: CustomerPermissions.Delete));
        var customer = await CreateCustomer(admin, "Private", "{\"secret\":\"hidden\",\"read_only\":\"protected\"}");
        using var staff = fixture.Client(tenant, [CustomerPermissions.Read, CustomerPermissions.Create, CustomerPermissions.Update]);
        var metadata = (await staff.GetFromJsonAsync<EntityMetadataResponse>(Metadata))!;
        Assert.DoesNotContain(metadata.CustomFields, field => field.Key == "secret");
        Assert.False(Assert.Single(metadata.CustomFields).CanWrite);
        var result = (await staff.GetFromJsonAsync<CustomerResponse>($"/api/customers/{customer.Id}"))!;
        Assert.False(result.CustomFields.TryGetProperty("secret", out _));
        var list = (await staff.GetFromJsonAsync<PagedResult<CustomerResponse>>("/api/customers"))!;
        Assert.False(Assert.Single(list.Items).CustomFields.TryGetProperty("secret", out _));
        var updated = await staff.PutAsJsonAsync($"/api/customers/{customer.Id}", new UpdateCustomerInput("Renamed", ExpectedVersion: customer.Version));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.False((await updated.Content.ReadFromJsonAsync<CustomerResponse>())!.CustomFields.TryGetProperty("secret", out _));
        result = (await admin.GetFromJsonAsync<CustomerResponse>($"/api/customers/{customer.Id}"))!;
        Assert.Equal("hidden", result.CustomFields.GetProperty("secret").GetString());
        Assert.Equal("protected", result.CustomFields.GetProperty("read_only").GetString());
        foreach (var key in new[] { "secret", "read_only" })
            Assert.Equal(HttpStatusCode.Forbidden, (await staff.PutAsJsonAsync($"/api/customers/{customer.Id}",
                new UpdateCustomerInput("Denied", ExpectedVersion: result.Version, CustomFields: Json($"{{\"{key}\":\"changed\"}}")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync(Filter("secret", "\"hidden\""))).StatusCode);
        var created = await staff.PostAsJsonAsync("/api/customers", new CustomerInput("No protected values"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.False((await created.Content.ReadFromJsonAsync<CustomerResponse>())!.CustomFields.TryGetProperty("secret", out _));
        using var limitedAdmin = fixture.Client(tenant, MetadataPermissions.All);
        var definitions = (await admin.GetFromJsonAsync<PagedResult<FieldDefinitionResponse>>($"{Definitions}?entityType=customers.customer"))!;
        var restricted = definitions.Items.Single(field => field.Key == "secret");
        Assert.Equal(HttpStatusCode.Forbidden, (await limitedAdmin.PutAsJsonAsync($"{Definitions}/{restricted.Id}",
            new UpdateFieldInput(1, restricted.Configuration with { ReadPermission = null }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limitedAdmin.DeleteAsync($"{Definitions}/{restricted.Id}?expectedVersion=1")).StatusCode);
    }

    [Theory]
    [InlineData("Text", "\"O'Reilly\"")]
    [InlineData("Integer", "42")]
    [InlineData("Decimal", "42.5")]
    [InlineData("Boolean", "false")]
    [InlineData("Date", "\"2026-12-07\"")]
    [InlineData("Select", "\"gold\"")]
    public async Task Typed_scalar_filters_execute_in_PostgreSQL_and_isolate_tenants(string type, string value)
    {
        using var owner = fixture.Client(Guid.NewGuid(), All);
        using var other = fixture.Client(Guid.NewGuid(), All);
        var settings = new FieldSettingsInput("Filter", Options: type == "Select" ? ["gold", "silver"] : null);
        await Define(owner, "value", type, settings);
        await Define(other, "value", type, settings);
        await CreateCustomer(owner, "Match", $"{{\"value\":{value}}}");
        await CreateCustomer(owner, "No value", "{}");
        var result = (await owner.GetFromJsonAsync<PagedResult<CustomerResponse>>(Filter("value", value)))!;
        Assert.Equal(1, result.TotalCount);
        Assert.Equal("Match", Assert.Single(result.Items).Name);
        Assert.Equal(0, (await other.GetFromJsonAsync<PagedResult<CustomerResponse>>(Filter("value", value)))!.TotalCount);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync(Filter("unknown", value))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync(Filter("value", "{}"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync("/api/customers?customField=value")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync("/api/customers?customValue=1")).StatusCode);
    }

    [Fact]
    public async Task Definitions_cannot_be_read_or_mutated_across_tenants()
    {
        var tenant = Guid.NewGuid();
        using var owner = fixture.Client(tenant, All);
        using var other = fixture.Client(Guid.NewGuid(), All);
        var field = await Define(owner, "isolated");
        Assert.Empty((await other.GetFromJsonAsync<EntityMetadataResponse>(Metadata))!.CustomFields);
        Assert.Empty((await other.GetFromJsonAsync<PagedResult<FieldDefinitionResponse>>($"{Definitions}?entityType=customers.customer"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Definitions}/{field.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"{Definitions}/{field.Id}", new UpdateFieldInput(1, new("Hijack")))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"{Definitions}/{field.Id}?expectedVersion=1")).StatusCode);
        await Define(other, "isolated", "Integer");
        await using var db = fixture.MetadataContext(tenant);
        Assert.Equal("Text", (await db.Fields.SingleAsync()).Type.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Metadata_persistence_rejects_detached_cross_tenant_writes(bool delete)
    {
        var tenant = Guid.NewGuid();
        using var owner = fixture.Client(tenant, All);
        var field = await Define(owner, "safe");
        var attackerTenant = Guid.NewGuid();
        await using var attacker = fixture.MetadataContext(attackerTenant);
        var spoof = CustomFieldDefinition.Create(attackerTenant, CustomerMetadata.EntityType, "safe", CustomFieldType.Text, new("Hijack"));
        attacker.Entry(spoof).Property(field => field.Id).CurrentValue = field.Id;
        if (delete) attacker.Remove(spoof); else attacker.Update(spoof);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => attacker.SaveChangesAsync());
        attacker.ChangeTracker.Clear();
        attacker.Fields.Add(CustomFieldDefinition.Create(tenant, CustomerMetadata.EntityType, "foreign", CustomFieldType.Text, new("Foreign")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => attacker.SaveChangesAsync());
    }

    [Fact]
    public async Task Schema_change_waits_for_in_progress_customer_write_transaction()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        await using var db = fixture.DbContext(tenant);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await EntitySchemaLocks.AcquireAsync(db, tenant, CustomerMetadata.EntityType, false, default);
        var pendingDefinition = client.PostAsJsonAsync(Definitions,
            new CreateFieldInput(CustomerMetadata.EntityType, "new_field", "Text", new("New field")));
        await WaitForAdvisoryWaiter(db);
        Assert.False(pendingDefinition.IsCompleted);
        await transaction.CommitAsync();
        Assert.Equal(HttpStatusCode.Created, (await pendingDefinition.WaitAsync(TimeSpan.FromSeconds(10))).StatusCode);
    }

    [Fact]
    public async Task Customer_write_waits_for_schema_change_and_validates_the_committed_schema()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        await using var db = fixture.MetadataContext(tenant);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await EntitySchemaLocks.AcquireAsync(db, tenant, CustomerMetadata.EntityType, true, default);
        db.Fields.Add(CustomFieldDefinition.Create(tenant, CustomerMetadata.EntityType, "new_required", CustomFieldType.Text, new("Required", true)));
        await db.SaveChangesAsync();
        var pendingWrite = client.PostAsJsonAsync("/api/customers", new CustomerInput("Cannot use old schema"));
        await WaitForAdvisoryWaiter(db);
        Assert.False(pendingWrite.IsCompleted);
        await transaction.CommitAsync();
        var response = await pendingWrite.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("CustomFields.new_required", await response.Content.ReadAsStringAsync());
        await using var customers = fixture.DbContext(tenant);
        Assert.Empty(customers.Customers);
    }

    [Fact]
    public async Task Concurrent_definition_edits_do_not_overwrite_each_other()
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var field = await Define(client, "versioned");
        var updates = await Task.WhenAll(
            client.PutAsJsonAsync($"{Definitions}/{field.Id}", new UpdateFieldInput(1, new("First"))),
            client.PutAsJsonAsync($"{Definitions}/{field.Id}", new UpdateFieldInput(1, new("Second"))));
        Assert.Single(updates, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(updates, response => response.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(2, (await client.GetFromJsonAsync<FieldDefinitionResponse>($"{Definitions}/{field.Id}"))!.Version);
    }

    [Fact]
    public async Task Inaccessible_required_fields_prevent_creation_and_definition_history_is_bounded()
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        await Define(admin, "required_secret", configuration: new("Required secret", Required: true, ReadPermission: CustomerPermissions.Delete));
        using var staff = fixture.Client(tenant, [CustomerPermissions.Read, CustomerPermissions.Create]);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/customers", new CustomerInput("Missing inaccessible value"))).StatusCode);
        await using var db = fixture.MetadataContext(tenant);
        for (var index = 1; index < 100; index++)
            db.Fields.Add(CustomFieldDefinition.Create(tenant, CustomerMetadata.EntityType, $"field_{index}", CustomFieldType.Text, new("Field")));
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(Definitions,
            new CreateFieldInput(CustomerMetadata.EntityType, "over_limit", "Text", new("Over limit")))).StatusCode);
    }

    private static async Task WaitForAdvisoryWaiter(DbContext db)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(10))
        {
            var waiting = await db.Database.SqlQueryRaw<int>(
                "SELECT COUNT(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())")
                .SingleAsync();
            if (waiting > 0) return;
            await Task.Delay(25);
        }
        Assert.Fail("The concurrent request did not reach its schema lock.");
    }

    private static async Task<FieldDefinitionResponse> Define(HttpClient client, string key, string type = "Text", FieldSettingsInput? configuration = null)
    {
        var response = await client.PostAsJsonAsync(Definitions, new CreateFieldInput(CustomerMetadata.EntityType, key, type, configuration ?? new(key)));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<FieldDefinitionResponse>())!;
    }
    private static async Task<CustomerResponse> CreateCustomer(HttpClient client, string name, string json)
    {
        var response = await client.PostAsJsonAsync("/api/customers", new CustomerInput(name, CustomFields: Json(json)));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CustomerResponse>())!;
    }
    private static JsonElement Json(string value) { using var json = JsonDocument.Parse(value); return json.RootElement.Clone(); }
    private static string Filter(string key, string json) => $"/api/customers?customField={Uri.EscapeDataString(key)}&customValue={Uri.EscapeDataString(json)}";
}
