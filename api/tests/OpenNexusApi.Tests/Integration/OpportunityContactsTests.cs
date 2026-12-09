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
using OpenNexus.Modules.Contacts.Persistence;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexus.Modules.Sales.Contracts;
using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Modules.Sales.Features.Opportunities;
using OpenNexus.Modules.Sales.Permissions;
using OpenNexus.Modules.Sales.Persistence;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexusApi.Tests.Infrastructure;
using Wolverine;

namespace OpenNexusApi.Tests.Integration;

public sealed class OpportunityContactsTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private const string Opportunities = "/api/sales/opportunities";
    private static IEnumerable<string> All => SalesPermissions.All.Concat(CustomerPermissions.All)
        .Concat(ContactPermissions.All).Concat(MetadataPermissions.All).Concat(DirectoryPermissions.All);

    [Fact]
    public async Task Selection_replacement_lifecycle_and_clearing_preserve_versions_and_audit()
    {
        using var g = await Graph();
        var opportunity = await Post<OpportunityResponse>(g.Client, Opportunities, g.Values with { ContactId = null });
        Assert.Null(opportunity.ContactId);
        var selected = await Edit(g, opportunity, g.Values);
        Assert.Equal(g.Contact.Id, selected.ContactId);
        var another = await Contact(g.Client, g.Customer);
        var replaced = await Edit(g, selected, g.Values with { ContactId = another.Id });
        Assert.Equal(another.Id, replaced.ContactId);
        Assert.Equal(HttpStatusCode.Conflict, (await g.Client.PutAsJsonAsync(Path(opportunity.Id),
            new UpdateOpportunityInput(selected.Version, g.Values))).StatusCode);
        var won = await Read<OpportunityResponse>(await g.Client.PostAsJsonAsync(Path(opportunity.Id) + "/status",
            new StatusInput(replaced.Version, "Won")), HttpStatusCode.OK);
        Assert.Equal(another.Id, won.ContactId);
        Assert.Equal(HttpStatusCode.Conflict, (await g.Client.PutAsJsonAsync(Path(opportunity.Id),
            new UpdateOpportunityInput(won.Version, g.Values with { ContactId = null }))).StatusCode);
        var reopened = await Read<OpportunityResponse>(await g.Client.PostAsJsonAsync(Path(opportunity.Id) + "/status",
            new StatusInput(won.Version, "Open")), HttpStatusCode.OK);
        Assert.Equal(another.Id, reopened.ContactId);
        var cleared = await Edit(g, reopened, g.Values with { ContactId = null });
        Assert.Null(cleared.ContactId);
        Assert.Equal(6, cleared.Version);
        Assert.Null((await g.Client.GetFromJsonAsync<OpportunityResponse>(Path(opportunity.Id)))!.ContactId);
        Assert.Equal(HttpStatusCode.NoContent, (await g.Client.DeleteAsync($"/api/contacts/{another.Id}?expectedVersion=1")).StatusCode);
        await Evidence(opportunity.Id, 6);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("foreign")]
    [InlineData("other_customer")]
    [InlineData("unassigned")]
    [InlineData("empty")]
    [InlineData("no_customer")]
    public async Task Invalid_contact_selections_do_not_create_or_edit_an_opportunity(string scenario)
    {
        using var g = await Graph();
        var input = g.Values;
        using var other = await Graph();
        var wrong = await Contact(g.Client, await Customer(g.Client));
        var unassigned = await Contact(g.Client, null);
        input = scenario switch
        {
            "missing" => input with { ContactId = Guid.NewGuid() },
            "foreign" => input with { ContactId = other.Contact.Id },
            "other_customer" => input with { ContactId = wrong.Id },
            "unassigned" => input with { ContactId = unassigned.Id },
            "empty" => input with { ContactId = Guid.Empty },
            _ => input with { CustomerId = null }
        };
        var created = await Post<OpportunityResponse>(g.Client, Opportunities, g.Values);
        Assert.Equal(HttpStatusCode.BadRequest, (await g.Client.PostAsJsonAsync(Opportunities, input)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await g.Client.PutAsJsonAsync(Path(created.Id), new UpdateOpportunityInput(1, input))).StatusCode);
        Assert.Equal(g.Contact.Id, (await g.Client.GetFromJsonAsync<OpportunityResponse>(Path(created.Id)))!.ContactId);
        await Evidence(created.Id, 1);
    }

    [Theory]
    [InlineData("contacts")]
    [InlineData("customers")]
    public async Task Selecting_a_contact_requires_current_contact_and_customer_read_grants(string missing)
    {
        using var g = await Graph();
        var permissions = SalesPermissions.All.Concat(missing == "contacts" ? [CustomerPermissions.Read] : [ContactPermissions.Read]);
        using var limited = fixture.Client(g.Tenant, permissions);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.PostAsJsonAsync(Opportunities, g.Values)).StatusCode);
        Assert.Equal(0, await OpportunityCount(g.Tenant));
    }

    [Fact]
    public async Task Contact_filter_is_authorized_paginated_and_tenant_scoped()
    {
        using var g = await Graph(); using var foreign = await Graph();
        var first = await Post<OpportunityResponse>(g.Client, Opportunities, g.Values);
        await Post<OpportunityResponse>(g.Client, Opportunities, g.Values with { Title = "Second" });
        await Post<OpportunityResponse>(g.Client, Opportunities, g.Values with { ContactId = null });
        var filter = Opportunities + $"?contactId={g.Contact.Id}";
        var page = (await g.Client.GetFromJsonAsync<PagedResult<OpportunityResponse>>(filter + "&pageSize=1"))!;
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(g.Contact.Id, Assert.Single(page.Items).ContactId);
        Assert.Single((await g.Client.GetFromJsonAsync<PagedResult<OpportunityResponse>>(filter + "&pageSize=1&page=2"))!.Items);
        foreach (var id in new[] { foreign.Contact.Id, Guid.NewGuid() })
            Assert.Empty((await g.Client.GetFromJsonAsync<PagedResult<OpportunityResponse>>(Opportunities + $"?contactId={id}"))!.Items);
        using var noContactRead = fixture.Client(g.Tenant, [SalesPermissions.OpportunitiesRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await noContactRead.GetAsync(filter)).StatusCode);
        Assert.Equal(g.Contact.Id, (await noContactRead.GetFromJsonAsync<OpportunityResponse>(Path(first.Id)))!.ContactId);
        Assert.Equal(HttpStatusCode.OK, (await noContactRead.GetAsync(Opportunities)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await g.Client.GetAsync(Opportunities + $"?contactId={Guid.Empty}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await g.Client.GetAsync(Opportunities + "?contactId=invalid")).StatusCode);
        var metadata = (await g.Client.GetFromJsonAsync<EntityMetadataResponse>("/api/metadata/entities/sales.opportunity"))!;
        Assert.Contains(metadata.Fields, field => field.Key == "contactId" && field.Type == "Guid");
    }

    [Fact]
    public async Task Revoking_contact_read_blocks_future_selections_and_filters_with_the_same_token()
    {
        using var g = await Graph();
        var opportunity = await Post<OpportunityResponse>(g.Client, Opportunities, g.Values);
        var role = Assert.Single((await g.Client.GetFromJsonAsync<PagedResult<RoleResponse>>("/api/roles"))!.Items);
        await Read<RoleResponse>(await g.Client.PutAsJsonAsync($"/api/roles/{role.Id}", new UpdateRoleInput(role.Name,
            role.Permissions.Where(p => p != ContactPermissions.Read).ToArray(), role.Version)), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Forbidden, (await g.Client.PostAsJsonAsync(Opportunities, g.Values)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await g.Client.GetAsync(Opportunities + $"?contactId={g.Contact.Id}")).StatusCode);
        Assert.Equal(g.Contact.Id, (await g.Client.GetFromJsonAsync<OpportunityResponse>(Path(opportunity.Id)))!.ContactId);
        var unlinked = await Edit(g, opportunity, g.Values with { ContactId = null });
        Assert.Null(unlinked.ContactId);
        await Evidence(opportunity.Id, 2);
    }

    [Theory]
    [InlineData("delete", false)]
    [InlineData("delete", true)]
    [InlineData("move", false)]
    [InlineData("move", true)]
    [InlineData("unassign", false)]
    [InlineData("unassign", true)]
    public async Task Referenced_contact_cannot_be_deleted_or_reparented_even_for_closed_opportunities(string action, bool close)
    {
        using var g = await Graph();
        var opportunity = await Post<OpportunityResponse>(g.Client, Opportunities, g.Values);
        if (close) await Read<OpportunityResponse>(await g.Client.PostAsJsonAsync(Path(opportunity.Id) + "/status", new StatusInput(1, "Won")), HttpStatusCode.OK);
        var response = action == "delete"
            ? await g.Client.DeleteAsync($"/api/contacts/{g.Contact.Id}?expectedVersion=1")
            : await g.Client.PutAsJsonAsync($"/api/contacts/{g.Contact.Id}",
                new UpdateContactInput(1, new ContactInput("Moved", "Contact", CustomerId: action == "move" ? await Customer(g.Client) : null)));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var contact = (await g.Client.GetFromJsonAsync<ContactResponse>($"/api/contacts/{g.Contact.Id}"))!;
        Assert.Equal(g.Customer, contact.CustomerId);
        Assert.Equal(1, contact.Version);
        await Evidence(g.Contact.Id, 1);
        await Evidence(opportunity.Id, close ? 2 : 1);
    }

    [Fact]
    public async Task Ordinary_contact_edits_and_inactivation_do_not_rewrite_linked_opportunities()
    {
        using var g = await Graph();
        var opportunity = await Post<OpportunityResponse>(g.Client, Opportunities, g.Values);
        var updated = await Read<ContactResponse>(await g.Client.PutAsJsonAsync($"/api/contacts/{g.Contact.Id}",
            new UpdateContactInput(1, new ContactInput("Renamed", "Contact", CustomerId: g.Customer, IsActive: false))), HttpStatusCode.OK);
        Assert.Equal(2, updated.Version);
        var current = (await g.Client.GetFromJsonAsync<OpportunityResponse>(Path(opportunity.Id)))!;
        Assert.Equal(1, current.Version);
        Assert.Equal(g.Contact.Id, current.ContactId);
        Assert.Equal(g.Contact.Id, (await Post<OpportunityResponse>(g.Client, Opportunities, g.Values)).ContactId);
    }

    [Fact]
    public async Task Contact_changes_preserve_document_customer_compatibility_and_protected_custom_fields()
    {
        using var g = await Graph();
        await Post<FieldDefinitionResponse>(g.Client, "/api/custom-field-definitions",
            new CreateFieldInput("sales.opportunity", "secret", "Text", new("Secret", ReadPermission: CustomerPermissions.Delete, WritePermission: CustomerPermissions.Delete)));
        var opportunity = await Post<OpportunityResponse>(g.Client, Opportunities, g.Values with { CustomFields = Json("{\"secret\":\"protected\"}") });
        await Post<DocumentResponse>(g.Client, "/api/sales/quotes", new DocumentInput("Quote", g.Customer, "PLN", [new("Item", 1, 100)], opportunity.Id));
        var anotherCustomer = await Customer(g.Client);
        var wrong = await Contact(g.Client, anotherCustomer);
        Assert.Equal(HttpStatusCode.Conflict, (await g.Client.PutAsJsonAsync(Path(opportunity.Id),
            new UpdateOpportunityInput(1, g.Values with { CustomerId = anotherCustomer, ContactId = wrong.Id }))).StatusCode);
        var otherContact = await Contact(g.Client, g.Customer);
        using var staff = fixture.Client(g.Tenant, SalesPermissions.All.Concat([CustomerPermissions.Read, ContactPermissions.Read]));
        var response = await Read<OpportunityResponse>(await staff.PutAsJsonAsync(Path(opportunity.Id),
            new UpdateOpportunityInput(1, g.Values with { ContactId = otherContact.Id })), HttpStatusCode.OK);
        Assert.False(response.CustomFields.TryGetProperty("secret", out _));
        var filtered = (await staff.GetFromJsonAsync<PagedResult<OpportunityResponse>>(Opportunities + $"?contactId={otherContact.Id}"))!;
        Assert.False(Assert.Single(filtered.Items).CustomFields.TryGetProperty("secret", out _));
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync(Opportunities + $"?contactId={otherContact.Id}&customField=secret&customValue=%22protected%22")).StatusCode);
        Assert.Equal("protected", (await g.Client.GetFromJsonAsync<OpportunityResponse>(Path(opportunity.Id)))!.CustomFields.GetProperty("secret").GetString());
        await Evidence(opportunity.Id, 2);
    }

    [Theory]
    [InlineData("foreign")]
    [InlineData("mismatch")]
    [InlineData("missing")]
    [InlineData("null_customer")]
    [InlineData("empty_contact")]
    public async Task Database_constraints_independently_reject_invalid_reference_combinations(string scenario)
    {
        using var g = await Graph(); using var other = await Graph();
        var contact = scenario == "foreign" ? other.Contact.Id : scenario == "missing" ? Guid.NewGuid() : g.Contact.Id;
        var customer = scenario == "mismatch" ? await Customer(g.Client) : g.Customer;
        var entity = DomainOpportunity(g, customer, contact);
        await using var db = fixture.SalesContext(g.Tenant);
        db.Opportunities.Add(entity);
        if (scenario == "null_customer") db.Entry(entity).Property(e => e.CustomerId).CurrentValue = null;
        if (scenario == "empty_contact") db.Entry(entity).Property(e => e.ContactId).CurrentValue = Guid.Empty;
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.IsType<PostgresException>(failure.InnerException);
        Assert.Equal(scenario is "null_customer" or "empty_contact" ? "23514" : "23503", ((PostgresException)failure.InnerException!).SqlState);
        Assert.Equal(0, await OpportunityCount(g.Tenant));
        await Evidence(entity.Id, 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Detached_spoofing_cannot_write_a_foreign_opportunity_with_valid_local_references(bool delete)
    {
        using var g = await Graph(); using var attacker = await Graph();
        var original = await Post<OpportunityResponse>(g.Client, Opportunities, g.Values);
        await using var db = fixture.SalesContext(attacker.Tenant);
        var spoof = DomainOpportunity(attacker, attacker.Customer, attacker.Contact.Id);
        db.Entry(spoof).Property(e => e.Id).CurrentValue = original.Id;
        if (delete) db.Remove(spoof); else db.Update(spoof);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        Assert.Equal(g.Contact.Id, (await g.Client.GetFromJsonAsync<OpportunityResponse>(Path(original.Id)))!.ContactId);
        await Evidence(original.Id, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Contact_reassignment_or_deletion_between_lookup_and_save_cannot_commit_an_invalid_link(bool delete)
    {
        using var g = await Graph();
        var anotherCustomer = await Customer(g.Client);
        await using var db = fixture.ContactsContext(g.Tenant);
        await using var tx = await db.Database.BeginTransactionAsync();
        var contact = await db.Contacts.SingleAsync(c => c.Id == g.Contact.Id);
        if (delete) db.Remove(contact);
        else contact.Update(1, "Moved", "Contact", null, null, null, anotherCustomer, true, null);
        await db.SaveChangesAsync();
        var pending = g.Client.PostAsJsonAsync(Opportunities, g.Values);
        await WaitForReferenceLock();
        Assert.False(pending.IsCompleted);
        await tx.CommitAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await pending.WaitAsync(TimeSpan.FromSeconds(10))).StatusCode);
        Assert.Equal(0, await OpportunityCount(g.Tenant));
        await Evidence(g.Contact.Id, 2);
        await using var evidence = fixture.OperationsContext();
        Assert.False(await evidence.Audit.AnyAsync(e => e.TenantId == g.Tenant && e.EntityType == "sales.opportunity"));
    }

    [Fact]
    public async Task Concurrent_contact_changes_with_one_observed_version_have_one_winner()
    {
        using var g = await Graph();
        var opportunity = await Post<OpportunityResponse>(g.Client, Opportunities, g.Values);
        var b = await Contact(g.Client, g.Customer); var c = await Contact(g.Client, g.Customer);
        var results = await Task.WhenAll(
            g.Client.PutAsJsonAsync(Path(opportunity.Id), new UpdateOpportunityInput(1, g.Values with { ContactId = b.Id })),
            g.Client.PutAsJsonAsync(Path(opportunity.Id), new UpdateOpportunityInput(1, g.Values with { ContactId = c.Id })));
        var winner = await Read<OpportunityResponse>(Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK), HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        var current = (await g.Client.GetFromJsonAsync<OpportunityResponse>(Path(opportunity.Id)))!;
        Assert.Equal(2, current.Version);
        Assert.Equal(winner.ContactId, current.ContactId);
        await Evidence(opportunity.Id, 2);
    }

    [Fact]
    public async Task Direct_wolverine_calls_enforce_input_lookup_filter_and_operation_access()
    {
        using var g = await Graph();
        await Authenticated(g.Client, async bus =>
        {
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<OpportunityResponse>(new CreateOpportunityCommand(g.Values with { ContactId = Guid.Empty })));
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<PagedResult<OpportunityResponse>>(new ListOpportunitiesQuery(ContactId: Guid.Empty)));
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<OpportunityResponse>(new CreateOpportunityCommand(g.Values with { ContactId = Guid.NewGuid() })));
        });
        using var limited = fixture.Client(g.Tenant, SalesPermissions.All.Concat([CustomerPermissions.Read]));
        await Authenticated(limited, async bus =>
        {
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<OpportunityResponse>(new CreateOpportunityCommand(g.Values)));
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<PagedResult<OpportunityResponse>>(new ListOpportunitiesQuery(ContactId: g.Contact.Id)));
        });
        using var denied = fixture.Client(g.Tenant, []);
        await Authenticated(denied, async bus =>
        {
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<OpportunityResponse>(new CreateOpportunityCommand(g.Values with { Title = "" })));
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<PagedResult<OpportunityResponse>>(new ListOpportunitiesQuery(Page: 0)));
        });
        Assert.Equal(0, await OpportunityCount(g.Tenant));
    }

    [Fact]
    public async Task Additive_migrations_preserve_populated_data_nullable_contacts_and_existing_constraints()
    {
        var databaseName = "sal02_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(fixture.ConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand("CREATE DATABASE \"" + databaseName + "\"", admin))
            await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = databaseName }.ConnectionString;
            var tenant = Guid.NewGuid(); var customer = Guid.NewGuid(); var contact = Guid.NewGuid(); var standalone = Guid.NewGuid();
            var pipeline = Guid.NewGuid(); var stage = Guid.NewGuid(); var opportunity = Guid.NewGuid();
            var time = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero); var json = "{\"legacy\":\"saved\"}";
            await using var customers = new CustomersDbContext(new DbContextOptionsBuilder<CustomersDbContext>().UseNpgsql(connection,
                pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "customers")).Options, new FixedTenant(tenant));
            await using var contacts = new ContactsDbContext(new DbContextOptionsBuilder<ContactsDbContext>().UseNpgsql(connection,
                pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "contacts")).Options, new FixedTenant(tenant));
            await using var sales = new SalesDbContext(new DbContextOptionsBuilder<SalesDbContext>().UseNpgsql(connection,
                pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "sales")).Options, new FixedTenant(tenant));
            await customers.Database.MigrateAsync();
            await contacts.GetService<IMigrator>().MigrateAsync("20261208144437_SharedAuditOutbox");
            await sales.GetService<IMigrator>().MigrateAsync("20261208182251_InitialSales");
            await customers.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO customers.customers ("Id","TenantId","Name","Status","CustomFields","CreatedAt","UpdatedAt")
                VALUES ({customer},{tenant},'Existing','Lead',{json}::jsonb,{time},{time});
                INSERT INTO contacts.contacts ("Id","TenantId","FirstName","LastName","CustomerId","IsActive","Version","CustomFields","CreatedAt","UpdatedAt")
                VALUES ({contact},{tenant},'Existing','Linked',{customer},true,4,{json}::jsonb,{time},{time}),
                       ({standalone},{tenant},'Existing','Standalone',NULL,true,3,{json}::jsonb,{time},{time});
                INSERT INTO sales.pipelines ("Id","TenantId","Name","NormalizedName","IsActive","Version","CreatedAt","UpdatedAt")
                VALUES ({pipeline},{tenant},'Existing','EXISTING',true,1,{time},{time});
                INSERT INTO sales.stages ("Id","TenantId","PipelineId","Name","Position","Probability","IsActive","CreatedAt","UpdatedAt")
                VALUES ({stage},{tenant},{pipeline},'Existing',0,20,true,{time},{time});
                INSERT INTO sales.opportunities ("Id","TenantId","Title","PipelineId","StageId","CustomerId","Amount","Currency","Probability","Status","Version","CustomFields","CreatedAt","UpdatedAt")
                VALUES ({opportunity},{tenant},'Existing',{pipeline},{stage},{customer},100,'PLN',20,'Open',7,{json}::jsonb,{time},{time});
                """);
            await contacts.Database.MigrateAsync();
            await sales.Database.MigrateAsync();
            var loaded = await sales.Opportunities.SingleAsync();
            Assert.Equal(opportunity, loaded.Id); Assert.Null(loaded.ContactId);
            Assert.Equal(customer, loaded.CustomerId); Assert.Equal(7, loaded.Version);
            Assert.Equal(time, loaded.CreatedAt); Assert.Equal(time, loaded.UpdatedAt);
            Assert.Equal("saved", loaded.CustomFields.GetProperty("legacy").GetString());
            var unassigned = await contacts.Contacts.SingleAsync(c => c.Id == standalone);
            Assert.Null(unassigned.CustomerId); Assert.Equal(3, unassigned.Version);
            Assert.Equal(4, (await contacts.Contacts.SingleAsync(c => c.Id == contact)).Version);
            Assert.Equal(9, await sales.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM pg_constraint WHERE contype='f' AND connamespace='sales'::regnamespace").SingleAsync());
            await sales.GetService<IMigrator>().MigrateAsync("20261208182251_InitialSales");
            await contacts.GetService<IMigrator>().MigrateAsync("20261208144437_SharedAuditOutbox");
            Assert.Equal(8, await sales.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM pg_constraint WHERE contype='f' AND connamespace='sales'::regnamespace").SingleAsync());
            Assert.Equal(2, await contacts.Contacts.CountAsync());
        }
        finally
        {
            // Only the GUID database created above in the disposable test PostgreSQL is removed.
            await using var drop = new NpgsqlCommand("DROP DATABASE \"" + databaseName + "\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private async Task<TestGraph> Graph()
    {
        var tenant = Guid.NewGuid(); var client = fixture.Client(tenant, All);
        var customer = await Customer(client);
        var contact = await Contact(client, customer);
        var pipeline = await Post<PipelineResponse>(client, "/api/sales/pipelines", new PipelineInput("Pipeline", [new("Stage", 20)]));
        return new(tenant, client, customer, contact, pipeline);
    }
    private sealed record TestGraph(Guid Tenant, HttpClient Client, Guid Customer, ContactResponse Contact, PipelineResponse Pipeline) : IDisposable
    {
        public OpportunityInput Values => new("Deal", Pipeline.Id, Pipeline.Stages[0].Id, 100, "PLN", Customer, ContactId: Contact.Id);
        public void Dispose() => Client.Dispose();
    }
    private static Opportunity DomainOpportunity(TestGraph g, Guid customer, Guid contact) => Opportunity.Create(g.Tenant, "Deal", null,
        g.Pipeline.Id, g.Pipeline.Stages[0].Id, 20, customer, 100, "PLN", null, null, contact);
    private static async Task<Guid> Customer(HttpClient client) => (await Post<CustomerResponse>(client, "/api/customers", new CustomerInput("Customer"))).Id;
    private static Task<ContactResponse> Contact(HttpClient client, Guid? customer) => Post<ContactResponse>(client, "/api/contacts", new ContactInput("Alex", "Contact", CustomerId: customer));
    private static Task<OpportunityResponse> Edit(TestGraph g, OpportunityResponse value, OpportunityInput input) =>
        Read<OpportunityResponse>(g.Client.PutAsJsonAsync(Path(value.Id), new UpdateOpportunityInput(value.Version, input)), HttpStatusCode.OK);
    private static string Path(Guid id) => Opportunities + "/" + id;
    private static async Task<T> Post<T>(HttpClient client, string path, object input) => await Read<T>(await client.PostAsJsonAsync(path, input), HttpStatusCode.Created);
    private static async Task<T> Read<T>(Task<HttpResponseMessage> response, HttpStatusCode expected) => await Read<T>(await response, expected);
    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
    private static JsonElement Json(string value) { using var json = JsonDocument.Parse(value); return json.RootElement.Clone(); }
    private async Task<int> OpportunityCount(Guid tenant) { await using var db = fixture.SalesContext(tenant); return await db.Opportunities.CountAsync(); }
    private async Task Evidence(Guid id, int expected)
    {
        await using var db = fixture.OperationsContext();
        var ids = await db.Audit.Where(e => e.EntityId == id).Select(e => e.Id).ToArrayAsync();
        Assert.Equal(expected, ids.Length);
        Assert.Equal(expected, await db.Outbox.CountAsync(e => ids.Contains(e.EventId)));
    }
    private async Task Authenticated(HttpClient token, Func<IMessageBus, Task> action)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>(); var previous = accessor.HttpContext;
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers.Authorization = token.DefaultRequestHeaders.Authorization!.ToString(); accessor.HttpContext = context;
        try
        {
            var result = await context.AuthenticateAsync("Bearer"); Assert.True(result.Succeeded); context.User = result.Principal!;
            await action(scope.ServiceProvider.GetRequiredService<IMessageBus>());
        }
        finally { accessor.HttpContext = previous; }
    }
    private async Task WaitForReferenceLock()
    {
        await using var observer = fixture.OperationsContext();
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (await observer.Database.SqlQueryRaw<bool>("SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE datname=current_database() AND wait_event_type='Lock' AND query LIKE '%INSERT INTO sales.opportunities%') AS \"Value\"").SingleAsync()) return;
            await Task.Delay(25);
        }
        Assert.Fail("Opportunity creation did not reach its contact reference lock.");
    }
    private sealed record FixedTenant(Guid? TenantId) : ITenantContext;
}
