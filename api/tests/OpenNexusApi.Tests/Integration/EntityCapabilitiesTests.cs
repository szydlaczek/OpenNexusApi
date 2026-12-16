using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Modules.Activities.Permissions;
using OpenNexus.Modules.Contacts.Contracts;
using OpenNexus.Modules.Contacts.Permissions;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Features;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexus.Modules.Sales.Contracts;
using OpenNexus.Modules.Sales.Permissions;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexusApi.Tests.Infrastructure;
using Wolverine;

namespace OpenNexusApi.Tests.Integration;

public sealed class EntityCapabilitiesTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static IEnumerable<string> All => CustomerPermissions.All.Concat(ContactPermissions.All)
        .Concat(ActivityPermissions.All).Concat(SalesPermissions.All).Concat(MetadataPermissions.All).Concat(DirectoryPermissions.All);
    private static string Route(string type) => "/api/metadata/entities/" + type;
    private static OperationCapabilityResponse Operation(EntityOperationsResponse response, string key) => Assert.Single(response.Operations, o => o.Key == key);

    [Theory]
    [InlineData("customers.customer", "customers.read", 6)]
    [InlineData("contacts.contact", "contacts.read", 6)]
    [InlineData("activities.activity", "activities.read", 9)]
    [InlineData("sales.opportunity", "sales.opportunities.read", 6)]
    [InlineData("sales.quote", "sales.quotes.read", 7)]
    [InlineData("sales.order", "sales.orders.read", 6)]
    public async Task Operations_match_real_http_routes_versions_and_full_metadata(string type, string readPermission, int count)
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var response = await client.GetAsync(Route(type) + "/operations");
        Assert.True(response.Headers.CacheControl?.NoStore);
        var operations = await Read<EntityOperationsResponse>(response, HttpStatusCode.OK);
        Assert.Equal(type, operations.EntityType);
        Assert.Equal("entity", operations.Scope);
        Assert.Equal(count, operations.Operations.Count);
        Assert.All(operations.Operations, o => Assert.True(o.IsGranted));
        Assert.All(operations.Operations.SelectMany(o => o.ConditionalPermissions), c => Assert.True(c.IsGranted));
        var fullResponse = await client.GetAsync(Route(type));
        Assert.True(fullResponse.Headers.CacheControl?.NoStore);
        var full = await Read<EntityMetadataResponse>(fullResponse, HttpStatusCode.OK);
        Assert.Equal("entity", full.CapabilityScope);
        Assert.Equal(JsonSerializer.Serialize(operations.Operations), JsonSerializer.Serialize(full.Operations));
        using var openapi = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        foreach (var operation in operations.Operations)
        {
            Assert.True(openapi.RootElement.GetProperty("paths").GetProperty(operation.Route).TryGetProperty(operation.HttpMethod.ToLowerInvariant(), out _));
            Assert.Equal(operation.Key switch { "delete" => "query.expectedVersion", "update" or "update-basic-details" or "transition" or "complete" or "reopen" or "convert" => "body.expectedVersion", _ => null },
                operation.ExpectedVersionLocation);
        }
        if (type == "activities.activity")
        {
            var basic = Operation(operations, "update-basic-details");
            Assert.Equal(ActivityPermissions.Update, Assert.Single(basic.RequiredPermissions));
            Assert.Empty(basic.ConditionalPermissions);
            Assert.Empty(basic.Transitions);
            Assert.Equal(Operation(operations, "update").AllowedRecordStatuses, basic.AllowedRecordStatuses);
            var complete = Operation(operations, "complete");
            Assert.Equal(ActivityPermissions.Update, Assert.Single(complete.RequiredPermissions));
            Assert.Empty(complete.ConditionalPermissions);
            Assert.Equal("task-only", Assert.Single(complete.Constraints));
            Assert.Equal(new[] { "Planned", "InProgress" }, complete.AllowedRecordStatuses);
            Assert.Equal(complete.AllowedRecordStatuses, complete.Transitions.Select(t => t.From));
            Assert.All(complete.Transitions, t => Assert.Equal("Completed", t.To));
            var reopen = Operation(operations, "reopen");
            Assert.Equal(ActivityPermissions.Update, Assert.Single(reopen.RequiredPermissions));
            Assert.Empty(reopen.ConditionalPermissions);
            Assert.Equal("task-only", Assert.Single(reopen.Constraints));
            Assert.Equal("Completed", Assert.Single(reopen.AllowedRecordStatuses));
            var transition = Assert.Single(reopen.Transitions);
            Assert.Equal(("Completed", "Planned"), (transition.From, transition.To));
        }
        using var reader = fixture.Client(Guid.NewGuid(), [readPermission]);
        var readable = await Operations(reader, type);
        Assert.All(readable.Operations, o => Assert.Equal(o.Key is "get" or "list" or "search", o.IsGranted));
        var write = Operation(readable, "create");
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(write.Route, new { })).StatusCode);
    }

    [Fact]
    public async Task Only_readable_entities_are_listed_and_unregistered_entities_have_no_operations()
    {
        using var client = fixture.Client(Guid.NewGuid(), [CustomerPermissions.Read]);
        var summaries = (await client.GetFromJsonAsync<EntitySummaryResponse[]>("/api/metadata/entities"))!;
        Assert.Equal("customers.customer", Assert.Single(summaries).EntityType);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Route("sales.order") + "/operations")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Route("directory.tenant") + "/operations")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Route("sales.pipeline") + "/operations")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Route("unknown.entity") + "/operations")).StatusCode);
    }

    [Theory]
    [InlineData("sales.orders.read")]
    [InlineData("sales.orders.create")]
    [InlineData("sales.quotes.convert")]
    public async Task Conversion_capability_requires_all_unconditional_permissions(string missing)
    {
        var grants = new[] { SalesPermissions.QuotesRead, SalesPermissions.QuotesConvert, SalesPermissions.OrdersRead, SalesPermissions.OrdersCreate };
        using var client = fixture.Client(Guid.NewGuid(), grants.Where(p => p != missing));
        var convert = Operation(await Operations(client, "sales.quote"), "convert");
        Assert.False(convert.IsGranted);
        Assert.Equal(4, convert.RequiredPermissions.Count);
        Assert.DoesNotContain(new("Accepted", "Converted"), Operation(await Operations(client, "sales.quote"), "transition").Transitions);
        Assert.Contains(new("Accepted", "Converted"), convert.Transitions);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/sales/quotes/{Guid.NewGuid()}/convert", new ConvertQuoteInput(3))).StatusCode);
    }

    [Fact]
    public async Task Conditional_customer_permission_does_not_deny_unlinked_contact_creation()
    {
        using var client = fixture.Client(Guid.NewGuid(), [ContactPermissions.Read, ContactPermissions.Create]);
        var operations = await Operations(client, "contacts.contact");
        var basic = Operation(operations, "update-basic-details");
        Assert.Equal("/api/contacts/{id}/basic-details", basic.Route);
        Assert.Equal(ContactPermissions.Update, Assert.Single(basic.RequiredPermissions));
        Assert.Empty(basic.ConditionalPermissions);
        var create = Operation(operations, "create");
        Assert.True(create.IsGranted);
        Assert.False(Assert.Single(create.ConditionalPermissions).IsGranted);
        await Read<ContactResponse>(await client.PostAsJsonAsync("/api/contacts", new ContactInput("Unlinked", "Contact")), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/contacts", new ContactInput("Linked", "Contact", CustomerId: Guid.NewGuid()))).StatusCode);
    }

    [Fact]
    public async Task Conditional_contact_filter_is_reported_without_denying_unfiltered_reads()
    {
        using var client = fixture.Client(Guid.NewGuid(), [SalesPermissions.OpportunitiesRead]);
        var list = Operation(await Operations(client, "sales.opportunity"), "list");
        Assert.True(list.IsGranted);
        var filter = Assert.Single(list.ConditionalPermissions);
        Assert.Equal("contact-filter", filter.Condition);
        Assert.False(filter.IsGranted);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(list.Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(list.Route + $"?contactId={Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Mandatory_pipeline_and_customer_prerequisites_are_not_mistaken_for_optional_grants()
    {
        using var client = fixture.Client(Guid.NewGuid(), [SalesPermissions.OpportunitiesRead, SalesPermissions.OpportunitiesCreate,
            SalesPermissions.OrdersRead, SalesPermissions.OrdersCreate]);
        Assert.False(Operation(await Operations(client, "sales.opportunity"), "create").IsGranted);
        Assert.False(Operation(await Operations(client, "sales.order"), "create").IsGranted);
    }

    [Fact]
    public async Task Granted_entity_operations_still_obey_record_status_versions_and_conversion_replay()
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        var customer = await Read<CustomerResponse>(await admin.PostAsJsonAsync("/api/customers", new CustomerInput("Customer")), HttpStatusCode.Created);
        var input = new DocumentInput("Quote", customer.Id, "PLN", [new("Item", 1, 100)]);
        var quote = await Read<DocumentResponse>(await admin.PostAsJsonAsync("/api/sales/quotes", input), HttpStatusCode.Created);
        await Read<DocumentResponse>(await admin.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/status", new StatusInput(1, "Sent")), HttpStatusCode.OK);
        var metadata = await Operations(admin, "sales.quote");
        Assert.True(Operation(metadata, "update").IsGranted);
        Assert.Equal("Draft", Assert.Single(Operation(metadata, "update").AllowedRecordStatuses));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"/api/sales/quotes/{quote.Id}", new UpdateDocumentInput(2, input))).StatusCode);
        await Read<DocumentResponse>(await admin.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/status", new StatusInput(2, "Accepted")), HttpStatusCode.OK);
        using var converter = fixture.Client(tenant, [SalesPermissions.QuotesRead, SalesPermissions.QuotesConvert, SalesPermissions.OrdersRead, SalesPermissions.OrdersCreate]);
        var capability = Operation(await Operations(converter, "sales.quote"), "convert");
        Assert.True(capability.IsGranted);
        Assert.All(capability.ConditionalPermissions, c => Assert.False(c.IsGranted));
        Assert.Equal(HttpStatusCode.Forbidden, (await converter.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/convert", new ConvertQuoteInput(3))).StatusCode);
        var order = await Read<DocumentResponse>(await admin.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/convert", new ConvertQuoteInput(3)), HttpStatusCode.OK);
        var replay = await Read<DocumentResponse>(await converter.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/convert", new ConvertQuoteInput(3)), HttpStatusCode.OK);
        Assert.Equal(order.Id, replay.Id);
        var orderMetadata = await Operations(admin, "sales.order");
        Assert.True(Operation(orderMetadata, "delete").IsGranted);
        Assert.Contains("conversion-history", Operation(orderMetadata, "delete").Constraints);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/sales/orders/{order.Id}?expectedVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"/api/customers/{customer.Id}", new UpdateCustomerInput("Stale", ExpectedVersion: 999))).StatusCode);
    }

    [Theory]
    [InlineData("write")]
    [InlineData("read")]
    [InlineData("membership")]
    [InlineData("tenant")]
    public async Task Existing_jwt_loses_capabilities_immediately_after_database_access_changes(string change)
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        using var member = fixture.Client(tenant, [CustomerPermissions.Read, CustomerPermissions.Update]);
        Assert.True(Operation(await Operations(member, "customers.customer"), "update").IsGranted);
        var me = (await member.GetFromJsonAsync<MeResponse>("/api/me"))!;
        var membership = (await admin.GetFromJsonAsync<PagedResult<MembershipResponse>>("/api/memberships?pageSize=100"))!.Items.Single(m => m.UserId == me.Profile.Id);
        if (change is "write" or "read")
        {
            var role = (await admin.GetFromJsonAsync<RoleResponse>($"/api/roles/{Assert.Single(membership.RoleIds)}"))!;
            await Read<RoleResponse>(await admin.PutAsJsonAsync($"/api/roles/{role.Id}", new UpdateRoleInput(role.Name,
                role.Permissions.Where(p => p != (change == "write" ? CustomerPermissions.Update : CustomerPermissions.Read)).ToArray(), role.Version)), HttpStatusCode.OK);
        }
        else if (change == "membership")
            await Read<MembershipResponse>(await admin.PutAsJsonAsync($"/api/memberships/{membership.Id}", new UpdateMembershipInput(false, membership.RoleIds, membership.Version)), HttpStatusCode.OK);
        else
            await Read<TenantResponse>(await admin.PutAsJsonAsync($"/api/tenants/{tenant}", new UpdateTenantInput("Disabled", false, 1)), HttpStatusCode.OK);
        if (change == "write")
        {
            Assert.False(Operation(await Operations(member, "customers.customer"), "update").IsGranted);
            Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync($"/api/customers/{Guid.NewGuid()}", new UpdateCustomerInput("Denied", ExpectedVersion: 1))).StatusCode);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(Route("customers.customer") + "/operations")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(Route("customers.customer"))).StatusCode);
            if (change == "read") Assert.Empty((await member.GetFromJsonAsync<EntitySummaryResponse[]>("/api/metadata/entities"))!);
        }
    }

    [Fact]
    public async Task Hidden_fields_foreign_fields_and_spoofed_record_selectors_do_not_leak_into_capabilities()
    {
        var tenant = Guid.NewGuid(); var foreignTenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All); using var foreign = fixture.Client(foreignTenant, All);
        var foreignCustomer = await Read<CustomerResponse>(await foreign.PostAsJsonAsync("/api/customers", new CustomerInput("Foreign business name")), HttpStatusCode.Created);
        await Read<FieldDefinitionResponse>(await admin.PostAsJsonAsync("/api/custom-field-definitions",
            new CreateFieldInput("customers.customer", "secret_field", "Text", new("Secret label", ReadPermission: CustomerPermissions.Delete))), HttpStatusCode.Created);
        await Read<FieldDefinitionResponse>(await foreign.PostAsJsonAsync("/api/custom-field-definitions",
            new CreateFieldInput("customers.customer", "foreign_field", "Text", new("Foreign label"))), HttpStatusCode.Created);
        using var reader = fixture.Client(tenant, [CustomerPermissions.Read]);
        var full = await reader.GetStringAsync(Route("customers.customer"));
        Assert.DoesNotContain("secret_field", full);
        Assert.DoesNotContain("foreign_field", full);
        var current = await reader.GetStringAsync(Route("customers.customer") + "/operations");
        var spoofed = await reader.GetStringAsync(Route("customers.customer") + $"/operations?recordId={foreignCustomer.Id}&tenantId={foreignTenant}");
        Assert.Equal(current, spoofed);
        Assert.DoesNotContain("secret_field", current);
        Assert.DoesNotContain("Foreign business name", current);
        Assert.DoesNotContain(foreignCustomer.Id.ToString(), current);
    }

    [Fact]
    public async Task Discovery_does_not_write_audit_or_source_events()
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        await using var db = fixture.OperationsContext();
        var audit = await db.Audit.CountAsync(); var outbox = await db.Outbox.CountAsync();
        var entities = (await client.GetFromJsonAsync<EntitySummaryResponse[]>("/api/metadata/entities"))!;
        Assert.Equal(6, entities.Length);
        foreach (var entity in entities)
        {
            await client.GetStringAsync(Route(entity.EntityType));
            await Operations(client, entity.EntityType);
        }
        Assert.Equal(audit, await db.Audit.CountAsync());
        Assert.Equal(outbox, await db.Outbox.CountAsync());
    }

    [Fact]
    public async Task Owner_gets_all_registered_capabilities_without_token_permission_claims()
    {
        using var provisioner = fixture.IdentityClient(ApiFixture.ProvisioningSubject);
        var tenant = await Read<TenantResponse>(await provisioner.PostAsJsonAsync("/api/tenants", new CreateTenantInput("Owner tenant")), HttpStatusCode.Created);
        using var owner = fixture.IdentityClient(ApiFixture.ProvisioningSubject, tenant.Id);
        var entities = (await owner.GetFromJsonAsync<EntitySummaryResponse[]>("/api/metadata/entities"))!;
        Assert.Equal(6, entities.Length);
        var count = 0;
        foreach (var entity in entities)
        {
            var response = await Operations(owner, entity.EntityType);
            Assert.All(response.Operations, o => Assert.True(o.IsGranted));
            Assert.All(response.Operations.SelectMany(o => o.ConditionalPermissions), c => Assert.True(c.IsGranted));
            count += response.Operations.Count;
        }
        Assert.Equal(40, count);
    }

    [Fact]
    public async Task Anonymous_missing_membership_and_token_only_permissions_cannot_access_capabilities()
    {
        using var anonymous = fixture.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Route("customers.customer") + "/operations")).StatusCode);
        using var token = fixture.ClientWithClaims([new Claim("tenant_id", Guid.NewGuid().ToString()), new Claim("permission", CustomerPermissions.Read)]);
        Assert.Equal(HttpStatusCode.Forbidden, (await token.GetAsync(Route("customers.customer") + "/operations")).StatusCode);
        using var provisioner = fixture.IdentityClient(ApiFixture.ProvisioningSubject, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await provisioner.GetAsync(Route("customers.customer") + "/operations")).StatusCode);
    }

    [Fact]
    public async Task Direct_wolverine_calls_require_membership_entity_read_and_validation()
    {
        using var reader = fixture.Client(Guid.NewGuid(), [CustomerPermissions.Read]);
        await Authenticated(reader, async bus =>
        {
            var response = await bus.InvokeAsync<EntityOperationsResponse?>(new GetEntityOperationsQuery("customers.customer"));
            Assert.True(Operation(response!, "list").IsGranted);
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<EntityOperationsResponse?>(new GetEntityOperationsQuery("sales.order")));
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<EntityOperationsResponse?>(new GetEntityOperationsQuery("")));
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<EntityOperationsResponse?>(new GetEntityOperationsQuery(new string('x', 101))));
            Assert.Null(await bus.InvokeAsync<EntityOperationsResponse?>(new GetEntityOperationsQuery("unknown.entity")));
        });
        using var missing = fixture.IdentityClient(Guid.NewGuid().ToString());
        await Authenticated(missing, async bus =>
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<EntityOperationsResponse?>(new GetEntityOperationsQuery(""))));
    }

    private static Task<EntityOperationsResponse> Operations(HttpClient client, string type) =>
        Read<EntityOperationsResponse>(client.GetAsync(Route(type) + "/operations"), HttpStatusCode.OK);
    private static async Task<T> Read<T>(Task<HttpResponseMessage> response, HttpStatusCode expected) => await Read<T>(await response, expected);
    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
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
}
