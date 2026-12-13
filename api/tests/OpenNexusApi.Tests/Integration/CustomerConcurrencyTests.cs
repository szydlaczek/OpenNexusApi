using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenNexus.Modules.Contacts.Contracts;
using OpenNexus.Modules.Contacts.Permissions;
using OpenNexus.Modules.Customers;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Features.DeleteCustomer;
using OpenNexus.Modules.Customers.Features.UpdateCustomer;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Domain;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Persistence;
using OpenNexusApi.Tests.Infrastructure;
using Wolverine;

namespace OpenNexusApi.Tests.Integration;

public sealed class CustomerConcurrencyTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Lifecycle_exposes_versions_ignores_server_owned_input_and_records_identical_edits()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant);
        var created = await Read<CustomerResponse>(await client.PostAsJsonAsync("/api/customers",
            new { name = "Original", version = 500, tenantId = Guid.NewGuid() }), HttpStatusCode.Created);
        Assert.Equal(1, created.Version);
        var path = $"/api/customers/{created.Id}";
        var persisted = (await client.GetFromJsonAsync<CustomerResponse>(path))!;
        Assert.Equal(1, persisted.Version);
        Assert.Equal(1, Assert.Single((await client.GetFromJsonAsync<PagedResult<CustomerResponse>>("/api/customers"))!.Items).Version);
        var metadata = (await client.GetFromJsonAsync<EntityMetadataResponse>("/api/metadata/entities/customers.customer"))!;
        var versionField = Assert.Single(metadata.Fields, field => field.Key == "version");
        Assert.True(versionField.ReadOnly);
        Assert.Equal("Integer", versionField.Type);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(path, new CustomerInput("Missing version"))).StatusCode);
        var edited = await Read<CustomerResponse>(await client.PutAsJsonAsync(path,
            new { name = "Original", expectedVersion = 1, version = 500, tenantId = Guid.NewGuid() }), HttpStatusCode.OK);
        Assert.Equal(2, edited.Version);
        Assert.Equal(persisted.CreatedAt, edited.CreatedAt);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(path + "?expectedVersion=2")).StatusCode);
        await Evidence(created.Id, 3);
        await using var db = fixture.OperationsContext();
        Assert.Equal(new[] { "Created", "Updated", "Deleted" }, await db.Audit.Where(e => e.EntityId == created.Id)
            .OrderBy(e => e.OccurredAt).Select(e => e.Operation).ToArrayAsync());
    }

    [Fact]
    public async Task Stale_edit_and_delete_preserve_winner_values_timestamps_and_evidence()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant);
        var customer = await Create(client);
        var path = $"/api/customers/{customer.Id}";
        var winner = await Read<CustomerResponse>(await client.PutAsJsonAsync(path,
            new UpdateCustomerInput("Winner", CustomFields: Json("{\"value\":2}"), ExpectedVersion: 1)), HttpStatusCode.OK);
        Assert.Equal(2, winner.Version);
        var persistedWinner = (await client.GetFromJsonAsync<CustomerResponse>(path))!;
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(path,
            new UpdateCustomerInput("Stale", CustomFields: Json("{\"value\":1}"), ExpectedVersion: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync(path + "?expectedVersion=1")).StatusCode);
        var current = (await client.GetFromJsonAsync<CustomerResponse>(path))!;
        Assert.Equal("Winner", current.Name);
        Assert.Equal(2, current.Version);
        Assert.Equal(2, current.CustomFields.GetProperty("value").GetInt32());
        Assert.Equal(persistedWinner.UpdatedAt, current.UpdatedAt);
        await Evidence(customer.Id, 2);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1L)]
    [InlineData(0L)]
    public async Task Invalid_edit_versions_are_validation_errors_with_no_writes(long? version)
    {
        using var client = fixture.Client(Guid.NewGuid());
        var customer = await Create(client);
        var result = await client.PutAsJsonAsync($"/api/customers/{customer.Id}", new UpdateCustomerInput("Invalid", ExpectedVersion: version));
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Contains("ExpectedVersion", await result.Content.ReadAsStringAsync());
        Assert.Equal("Original", (await client.GetFromJsonAsync<CustomerResponse>($"/api/customers/{customer.Id}"))!.Name);
        await Evidence(customer.Id, 1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?expectedVersion=null")]
    [InlineData("?expectedVersion=0")]
    [InlineData("?expectedVersion=-1")]
    [InlineData("?expectedVersion=abc")]
    [InlineData("?expectedVersion=1.5")]
    [InlineData("?expectedVersion=9223372036854775808")]
    public async Task Invalid_delete_versions_are_bad_requests(string query)
    {
        using var client = fixture.Client(Guid.NewGuid());
        var customer = await Create(client);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync($"/api/customers/{customer.Id}" + query)).StatusCode);
        await Evidence(customer.Id, 1);
        Assert.Equal(1, (await client.GetFromJsonAsync<CustomerResponse>($"/api/customers/{customer.Id}"))!.Version);
    }

    [Fact]
    public async Task Concurrent_edits_with_one_observed_version_have_one_winner()
    {
        using var client = fixture.Client(Guid.NewGuid());
        var customer = await Create(client);
        var path = $"/api/customers/{customer.Id}";
        var responses = await Task.WhenAll(
            client.PutAsJsonAsync(path, new UpdateCustomerInput("First", ExpectedVersion: 1)),
            client.PutAsJsonAsync(path, new UpdateCustomerInput("Second", ExpectedVersion: 1)));
        var winner = await Read<CustomerResponse>(Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK), HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        var current = (await client.GetFromJsonAsync<CustomerResponse>(path))!;
        Assert.Equal(winner.Name, current.Name);
        Assert.Equal(2, current.Version);
        await Evidence(customer.Id, 2);
    }

    [Fact]
    public async Task Concurrent_edit_and_delete_using_one_version_cannot_both_succeed()
    {
        using var client = fixture.Client(Guid.NewGuid());
        var customer = await Create(client);
        var path = $"/api/customers/{customer.Id}";
        var editTask = client.PutAsJsonAsync(path, new UpdateCustomerInput("Winner", ExpectedVersion: 1));
        var deleteTask = client.DeleteAsync(path + "?expectedVersion=1");
        await Task.WhenAll(editTask, deleteTask);
        var edit = await editTask;
        var delete = await deleteTask;
        if (edit.StatusCode == HttpStatusCode.OK)
        {
            Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
            Assert.Equal(2, (await client.GetFromJsonAsync<CustomerResponse>(path))!.Version);
        }
        else
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        }
        await Evidence(customer.Id, 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ef_predicates_reject_stale_update_and_delete_independently_of_handler_locks(bool delete)
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant);
        var customer = await Create(client);
        await using var first = fixture.DbContext(tenant);
        await using var stale = fixture.DbContext(tenant);
        var winner = await first.Customers.SingleAsync(e => e.Id == customer.Id);
        var loser = await stale.Customers.SingleAsync(e => e.Id == customer.Id);
        winner.Update(1, "Winner", null, null, "Active", null);
        await first.SaveChangesAsync();
        if (delete) stale.Remove(loser);
        else loser.Update(1, "Stale", null, null, "Inactive", null);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        Assert.Equal("Winner", (await client.GetFromJsonAsync<CustomerResponse>($"/api/customers/{customer.Id}"))!.Name);
        await Evidence(customer.Id, 2);
    }

    [Fact]
    public async Task Missing_records_and_foreign_records_remain_not_found_with_valid_versions()
    {
        using var owner = fixture.Client(Guid.NewGuid());
        using var other = fixture.Client(Guid.NewGuid());
        var customer = await Create(owner);
        foreach (var id in new[] { customer.Id, Guid.NewGuid() })
        {
            var path = $"/api/customers/{id}";
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(path, new UpdateCustomerInput("Injected", ExpectedVersion: 1))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(path + "?expectedVersion=1")).StatusCode);
        }
        await Evidence(customer.Id, 1);
    }

    [Fact]
    public async Task Direct_wolverine_calls_require_versions_and_authorize_before_validation()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant);
        var customer = await Create(client);
        await Authenticated(client, async bus =>
        {
            var failure = await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<CustomerResponse?>(
                new UpdateCustomerCommand(customer.Id, new UpdateCustomerInput("Missing"))));
            Assert.Contains(failure.Errors, e => e.PropertyName == "ExpectedVersion");
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<bool>(new DeleteCustomerCommand(customer.Id)));
            var values = await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<CustomerResponse?>(
                new UpdateCustomerCommand(customer.Id, new UpdateCustomerInput("", ExpectedVersion: 1))));
            Assert.Contains(values.Errors, e => e.PropertyName == "Name");
        });
        using var denied = fixture.Client(tenant, [CustomerPermissions.Read]);
        await Authenticated(denied, async bus =>
        {
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<CustomerResponse?>(
                new UpdateCustomerCommand(customer.Id, new UpdateCustomerInput(""))));
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<bool>(new DeleteCustomerCommand(customer.Id)));
        });
        using var anonymous = fixture.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync($"/api/customers/{customer.Id}", new { name = "Denied" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.DeleteAsync($"/api/customers/{customer.Id}")).StatusCode);
        await Evidence(customer.Id, 1);
    }

    [Fact]
    public async Task Protected_and_historical_fields_survive_current_edits_and_stale_callers_cannot_restore_old_values()
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, CustomerPermissions.All.Concat(MetadataPermissions.All));
        var customer = await Create(admin, "{\"legacy\":\"saved\",\"version\":\"nested\",\"secret\":\"before\",\"visible\":\"old\"}");
        foreach (var key in new[] { "secret", "visible" })
            await Read<FieldDefinitionResponse>(await admin.PostAsJsonAsync("/api/custom-field-definitions",
                new CreateFieldInput(CustomerMetadata.EntityType, key, "Text",
                    key == "secret" ? new("Secret", ReadPermission: CustomerPermissions.Delete, WritePermission: CustomerPermissions.Delete) : new("Visible"))), HttpStatusCode.Created);
        var path = $"/api/customers/{customer.Id}";
        await Read<CustomerResponse>(await admin.PutAsJsonAsync(path,
            new UpdateCustomerInput("Admin", CustomFields: Json("{\"secret\":\"new\",\"visible\":\"new\"}"), ExpectedVersion: 1)), HttpStatusCode.OK);
        using var staff = fixture.Client(tenant, [CustomerPermissions.Read, CustomerPermissions.Update]);
        // The stale check precedes field-level validation; the old secret never reaches persistence.
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PutAsJsonAsync(path,
            new UpdateCustomerInput("Stale", CustomFields: Json("{\"secret\":\"before\",\"visible\":\"old\"}"), ExpectedVersion: 1))).StatusCode);
        var result = await Read<CustomerResponse>(await staff.PutAsJsonAsync(path,
            new UpdateCustomerInput("Staff", CustomFields: Json("{\"visible\":\"staff\"}"), ExpectedVersion: 2)), HttpStatusCode.OK);
        Assert.Equal(3, result.Version);
        Assert.False(result.CustomFields.TryGetProperty("secret", out _));
        var stored = (await admin.GetFromJsonAsync<CustomerResponse>(path))!;
        Assert.Equal("new", stored.CustomFields.GetProperty("secret").GetString());
        Assert.Equal("staff", stored.CustomFields.GetProperty("visible").GetString());
        Assert.Equal("saved", stored.CustomFields.GetProperty("legacy").GetString());
        Assert.Equal("nested", stored.CustomFields.GetProperty("version").GetString());
        await Evidence(customer.Id, 3);
    }

    [Fact]
    public async Task Basic_edits_preserve_hidden_and_visible_values_even_when_the_same_user_gains_field_access()
    {
        var tenant = Guid.NewGuid();
        using var staff = fixture.Client(tenant, [CustomerPermissions.Read, CustomerPermissions.Update]);
        await using var directory = fixture.DirectoryContext(tenant);
        var role = await directory.Roles.SingleAsync();
        using var admin = fixture.Client(tenant, CustomerPermissions.All.Concat(MetadataPermissions.All));
        var customer = await Create(admin, """{"legacy":{"x":1},"secret":"private","visible":"saved"}""");
        foreach (var key in new[] { "secret", "visible" })
            await Read<FieldDefinitionResponse>(await admin.PostAsJsonAsync("/api/custom-field-definitions",
                new CreateFieldInput(CustomerMetadata.EntityType, key, "Text",
                    key == "secret" ? new("Secret", ReadPermission: CustomerPermissions.Delete, WritePermission: CustomerPermissions.Delete) : new("Visible"))), HttpStatusCode.Created);

        var path = $"/api/customers/{customer.Id}";
        var basic = path + "/basic-details";
        var first = await Read<CustomerResponse>(await staff.PutAsJsonAsync(basic,
            new { name = "First", expectedVersion = 1 }), HttpStatusCode.OK);
        Assert.False(first.CustomFields.TryGetProperty("secret", out _));
        Assert.Equal("saved", first.CustomFields.GetProperty("visible").GetString());
        var observed = (await staff.GetFromJsonAsync<CustomerResponse>(path))!;
        Assert.Equal(2, observed.Version);
        Assert.False(observed.CustomFields.TryGetProperty("secret", out _));

        role.Update(role.Version, role.Name, CustomerPermissions.All, new(tenant, false, CustomerPermissions.All));
        await directory.SaveChangesAsync();
        var input = new { name = "Second", email = "office@example.com", phone = "123", status = "Active", expectedVersion = observed.Version };
        var saved = await Read<CustomerResponse>(await staff.PutAsJsonAsync(basic, input), HttpStatusCode.OK);
        Assert.Equal(3, saved.Version);
        Assert.Equal((input.name, input.email, input.phone, input.status), (saved.Name, saved.Email, saved.Phone, saved.Status));
        Assert.True(JsonElement.DeepEquals(customer.CustomFields, saved.CustomFields));

        var winner = await admin.GetStringAsync(path);
        Assert.True(JsonElement.DeepEquals(customer.CustomFields, (await admin.GetFromJsonAsync<CustomerResponse>(path))!.CustomFields));
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PutAsJsonAsync(basic, new { name = "Stale", expectedVersion = 2 })).StatusCode);
        Assert.Equal(winner, await admin.GetStringAsync(path));
        await Evidence(customer.Id, 3);
    }

    [Fact]
    public async Task Preserve_mode_rejects_custom_input_invalid_details_and_unauthorized_writes()
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant);
        var customer = await Create(admin, """{"original":true}""");
        var path = $"/api/customers/{customer.Id}";
        var basic = path + "/basic-details";
        var before = await admin.GetStringAsync(path);
        foreach (var fields in new[] { "null", "{}", """{"original":false}""" })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(basic,
                new { name = "Rejected", customFields = Json(fields), expectedVersion = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(basic, new { name = "", expectedVersion = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(basic, new { name = "Missing" })).StatusCode);
        using var reader = fixture.Client(tenant, [CustomerPermissions.Read]);
        using var foreign = fixture.Client(Guid.NewGuid());
        using var anonymous = fixture.Factory.CreateClient();
        var input = new { name = "Rejected", expectedVersion = 1 };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync(basic, input)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync(basic, input)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PutAsJsonAsync(basic, input)).StatusCode);
        Assert.Equal(before, await admin.GetStringAsync(path));
        await Evidence(customer.Id, 1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?preserveCustomFields=false")]
    [InlineData("?preserveCustomFields=true")]
    public async Task Standard_edit_still_replaces_omitted_writable_fields(string query)
    {
        using var admin = fixture.Client(Guid.NewGuid(), CustomerPermissions.All.Concat(MetadataPermissions.All));
        await Read<FieldDefinitionResponse>(await admin.PostAsJsonAsync("/api/custom-field-definitions",
            new CreateFieldInput(CustomerMetadata.EntityType, "visible", "Text", new("Visible"))), HttpStatusCode.Created);
        var customer = await Create(admin, """{"visible":"replace"}""");
        var result = await Read<CustomerResponse>(await admin.PutAsJsonAsync($"/api/customers/{customer.Id}{query}",
            new { name = "Standard", expectedVersion = 1 }), HttpStatusCode.OK);
        Assert.Empty(result.CustomFields.EnumerateObject());
    }

    [Fact]
    public async Task Edit_waits_for_schema_lock_and_validates_the_committed_schema_without_consuming_version()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, CustomerPermissions.All.Concat(MetadataPermissions.All));
        var customer = await Create(client);
        await using var db = fixture.MetadataContext(tenant);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await EntitySchemaLocks.AcquireAsync(db, tenant, CustomerMetadata.EntityType, true, default);
        db.Fields.Add(CustomFieldDefinition.Create(tenant, CustomerMetadata.EntityType, "required_value", CustomFieldType.Text, new("Required", true)));
        await db.SaveChangesAsync();
        var pending = client.PutAsJsonAsync($"/api/customers/{customer.Id}", new UpdateCustomerInput("Blocked", ExpectedVersion: 1));
        await WaitForLock(db, true);
        Assert.False(pending.IsCompleted);
        await transaction.CommitAsync();
        var response = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("CustomFields.required_value", await response.Content.ReadAsStringAsync());
        Assert.Equal(1, (await client.GetFromJsonAsync<CustomerResponse>($"/api/customers/{customer.Id}"))!.Version);
        await Evidence(customer.Id, 1);
    }

    [Fact]
    public async Task Waiting_edit_checks_version_after_the_row_lock_is_released()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant);
        var customer = await Create(client);
        await using var db = fixture.DbContext(tenant);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var winner = await db.Customers.FromSqlInterpolated(
            $"SELECT * FROM customers.customers WHERE \"Id\"={customer.Id} AND \"TenantId\"={tenant} FOR UPDATE").SingleAsync();
        var pending = client.PutAsJsonAsync($"/api/customers/{customer.Id}", new UpdateCustomerInput("Stale", ExpectedVersion: 1));
        await WaitForLock(db, false);
        winner.Update(1, "Winner", null, null, "Active", null);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await pending.WaitAsync(TimeSpan.FromSeconds(10))).StatusCode);
        Assert.Equal("Winner", (await client.GetFromJsonAsync<CustomerResponse>($"/api/customers/{customer.Id}"))!.Name);
        await Evidence(customer.Id, 2);
    }

    [Fact]
    public async Task Migration_backfills_populated_customers_without_changing_json_identity_or_timestamps()
    {
        var databaseName = "cust01_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(fixture.ConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand("CREATE DATABASE \"" + databaseName + "\"", admin))
            await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = databaseName }.ConnectionString;
            var options = new DbContextOptionsBuilder<CustomersDbContext>().UseNpgsql(connection,
                pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "customers")).Options;
            var tenant = Guid.NewGuid(); var id = Guid.NewGuid();
            var timestamp = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);
            var storedJson = "{\"legacy\":\"saved\",\"version\":\"nested\"}";
            await using var db = new CustomersDbContext(options, new FixedTenant(tenant));
            await db.GetService<IMigrator>().MigrateAsync("20261208144429_SharedAuditOutbox");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO customers.customers ("Id","TenantId","Name","Status","CustomFields","CreatedAt","UpdatedAt")
                VALUES ({id},{tenant},'Existing','Lead',{storedJson}::jsonb,{timestamp},{timestamp})
                """);
            await db.Database.MigrateAsync();
            var customer = await db.Customers.SingleAsync();
            Assert.Equal(1, customer.Version);
            Assert.Equal(id, customer.Id);
            Assert.Equal(tenant, customer.TenantId);
            Assert.Equal(timestamp, customer.CreatedAt);
            Assert.Equal(timestamp, customer.UpdatedAt);
            Assert.Equal("saved", customer.CustomFields.GetProperty("legacy").GetString());
            Assert.Equal("nested", customer.CustomFields.GetProperty("version").GetString());
            await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(
                "UPDATE customers.customers SET \"Version\"=0"));
        }
        finally
        {
            // Only this test-created GUID database in the disposable PostgreSQL container is removed.
            await using var drop = new NpgsqlCommand("DROP DATABASE \"" + databaseName + "\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Referenced_customer_delete_rolls_back_without_phantom_evidence()
    {
        using var client = fixture.Client(Guid.NewGuid(), CustomerPermissions.All.Concat(ContactPermissions.All));
        var customer = await Create(client);
        await Read<ContactResponse>(await client.PostAsJsonAsync("/api/contacts",
            new ContactInput("Linked", "Contact", CustomerId: customer.Id)), HttpStatusCode.Created);
        var path = $"/api/customers/{customer.Id}";
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync(path + "?expectedVersion=1")).StatusCode);
        Assert.Equal(1, (await client.GetFromJsonAsync<CustomerResponse>(path))!.Version);
        await Evidence(customer.Id, 1);
    }

    private async Task Evidence(Guid id, int expected)
    {
        await using var db = fixture.OperationsContext();
        var auditIds = await db.Audit.Where(e => e.EntityId == id).Select(e => e.Id).ToArrayAsync();
        Assert.Equal(expected, auditIds.Length);
        Assert.Equal(expected, await db.Outbox.CountAsync(e => auditIds.Contains(e.EventId)));
    }
    private static async Task<CustomerResponse> Create(HttpClient client, string json = "{}") =>
        await Read<CustomerResponse>(await client.PostAsJsonAsync("/api/customers", new CustomerInput("Original", CustomFields: Json(json))), HttpStatusCode.Created);
    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
    private static JsonElement Json(string value) { using var json = JsonDocument.Parse(value); return json.RootElement.Clone(); }
    private async Task Authenticated(HttpClient token, Func<IMessageBus, Task> action)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers.Authorization = token.DefaultRequestHeaders.Authorization!.ToString();
        accessor.HttpContext = context;
        try
        {
            var result = await context.AuthenticateAsync("Bearer");
            Assert.True(result.Succeeded); context.User = result.Principal!;
            await action(scope.ServiceProvider.GetRequiredService<IMessageBus>());
        }
        finally { accessor.HttpContext = previous; }
    }
    private static async Task WaitForLock(DbContext db, bool advisory)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(10))
        {
            var count = advisory
                ? await db.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM pg_locks WHERE locktype='advisory' AND NOT granted AND database=(SELECT oid FROM pg_database WHERE datname=current_database())").SingleAsync()
                : await db.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM pg_locks w WHERE NOT w.granted AND EXISTS (SELECT 1 FROM pg_locks h WHERE h.pid=w.pid AND h.relation='customers.customers'::regclass AND h.database=(SELECT oid FROM pg_database WHERE datname=current_database()))").SingleAsync();
            if (count > 0) return;
            await Task.Delay(25);
        }
        Assert.Fail("The request did not reach its database lock.");
    }
    private sealed record FixedTenant(Guid? TenantId) : ITenantContext;
}
