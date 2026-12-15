using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Domain;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Platform.Core.Contracts;
using OpenNexusApi.Tests.Infrastructure;

namespace OpenNexusApi.Tests.Integration;

public sealed class CustomersApiTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Swagger_browses_the_existing_document_with_all_described_API_routes()
    {
        using var client = fixture.Factory.CreateClient();
        Assert.Contains("OpenNexus API", await client.GetStringAsync("/swagger"));
        var script = await client.GetStringAsync("/swagger/index.js");
        Assert.Contains("../openapi/v1.json", script);
        Assert.Contains("\"persistAuthorization\":false", script);
        Assert.Contains("\"supportedSubmitMethods\":[]", script);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/swagger/swagger-ui-bundle.js")).StatusCode);

        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var paths = document.RootElement.GetProperty("paths");
        var routes = fixture.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/", StringComparison.Ordinal) == true &&
                        e.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>()?.ExcludeFromDescription != true);
        Assert.NotEmpty(routes);
        foreach (var route in routes)
        {
            // OpenAPI drops route constraints such as {id:guid}.
            var path = Regex.Replace(route.RoutePattern.RawText!, @":[^}]+(?=})", "").TrimEnd('/');
            foreach (var method in route.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods)
                Assert.True(paths.GetProperty(path).TryGetProperty(method.ToLowerInvariant(), out _), $"{method} {path}");
        }
    }

    [Fact]
    public async Task Health_and_openapi_are_available_and_modules_are_discovered()
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, fixture.ReadinessBeforeMigrations);
        using var anonymous = fixture.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/health/ready")).StatusCode);
        var openapi = await anonymous.GetStringAsync("/openapi/v1.json");
        using var document = JsonDocument.Parse(openapi);
        var paths = document.RootElement.GetProperty("paths");
        var full = paths.GetProperty("/api/customers/{id}").GetProperty("put");
        Assert.DoesNotContain(full.GetProperty("parameters").EnumerateArray(),
            p => p.GetProperty("name").GetString() == "preserveCustomFields");
        var basic = paths.GetProperty("/api/customers/{id}/basic-details").GetProperty("put");
        Assert.True(basic.GetProperty("responses").TryGetProperty("409", out _));
        var schema = basic.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        var schemaName = schema.GetProperty("$ref").GetString()!.Split('/').Last();
        var properties = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(schemaName).GetProperty("properties");
        Assert.True(properties.TryGetProperty("expectedVersion", out _));
        Assert.False(properties.TryGetProperty("customFields", out _));
        using var client = fixture.Client(Guid.NewGuid());
        Assert.Contains("customers", await client.GetStringAsync("/api/modules"));
    }

    [Fact]
    public async Task Anonymous_requests_are_rejected()
    {
        using var client = fixture.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task Invalid_signature_is_rejected()
    {
        using var client = fixture.Client(Guid.NewGuid());
        var token = client.DefaultRequestHeaders.Authorization!.Parameter!;
        var segments = token.Split('.');
        segments[2] = (segments[2][0] == 'A' ? "B" : "A") + segments[2][1..];
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", string.Join('.', segments));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task Permissions_are_required_for_each_operation()
    {
        using var client = fixture.Client(Guid.NewGuid(), [CustomerPermissions.Read]);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/customers", new CustomerInput("Acme"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/api/customers/{Guid.NewGuid()}", new CustomerInput("Acme"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"/api/customers/{Guid.NewGuid()}")).StatusCode);
        using var noPermissions = fixture.Client(Guid.NewGuid(), []);
        Assert.Equal(HttpStatusCode.Forbidden, (await noPermissions.GetAsync("/api/customers")).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Missing_or_invalid_tenant_is_rejected(string? tenant)
    {
        var claims = new List<Claim> { new("permission", CustomerPermissions.Read) };
        if (tenant is not null)
        {
            claims.Add(new Claim("tenant_id", tenant));
        }
        using var client = fixture.ClientWithClaims(claims);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task Ambiguous_tenant_claims_are_rejected()
    {
        using var client = fixture.ClientWithClaims([
            new("tenant_id", Guid.NewGuid().ToString()), new("tenant_id", Guid.NewGuid().ToString()),
            new("permission", CustomerPermissions.Read)]);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task Crud_persists_jsonb_and_pagination_and_filters_work()
    {
        using var client = fixture.Client(Guid.NewGuid());
        using var fields = JsonDocument.Parse("{\"nip\":\"1234567890\"}");
        var input = new CustomerInput("Acme", "office@acme.com", CustomFields: fields.RootElement);
        var created = await client.PostAsJsonAsync("/api/customers", input);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var customer = (await created.Content.ReadFromJsonAsync<CustomerResponse>())!;
        Assert.Equal($"/api/customers/{customer.Id}", created.Headers.Location!.ToString());
        Assert.Equal("1234567890", customer.CustomFields.GetProperty("nip").GetString());
        Assert.NotEqual(default, customer.CreatedAt);
        var loaded = (await client.GetFromJsonAsync<CustomerResponse>($"/api/customers/{customer.Id}"))!;
        Assert.Equal("1234567890", loaded.CustomFields.GetProperty("nip").GetString());

        var list = (await client.GetFromJsonAsync<PagedResult<CustomerResponse>>("/api/customers?pageSize=1&search=Acme&status=Lead"))!;
        Assert.Single(list.Items);
        Assert.Equal(1, list.TotalCount);
        Assert.Empty((await client.GetFromJsonAsync<PagedResult<CustomerResponse>>("/api/customers?page=2&pageSize=1"))!.Items);
        Assert.Empty((await client.GetFromJsonAsync<PagedResult<CustomerResponse>>("/api/customers?status=Active"))!.Items);

        var update = await client.PutAsJsonAsync($"/api/customers/{customer.Id}", new UpdateCustomerInput(input.Name, input.Email, input.Phone, "Active", input.CustomFields, customer.Version));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal("Active", (await client.GetFromJsonAsync<CustomerResponse>($"/api/customers/{customer.Id}"))!.Status);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/customers/{customer.Id}?expectedVersion=2")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/customers/{customer.Id}")).StatusCode);
    }

    [Fact]
    public async Task Other_tenant_cannot_read_update_or_delete_a_customer()
    {
        using var owner = fixture.Client(Guid.NewGuid());
        using var other = fixture.Client(Guid.NewGuid());
        var response = await owner.PostAsJsonAsync("/api/customers", new CustomerInput("Private customer"));
        var customer = (await response.Content.ReadFromJsonAsync<CustomerResponse>())!;
        var path = $"/api/customers/{customer.Id}";
        Assert.Empty((await other.GetFromJsonAsync<PagedResult<CustomerResponse>>("/api/customers"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(path, new UpdateCustomerInput("Hijacked", ExpectedVersion: customer.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(path + $"?expectedVersion={customer.Version}")).StatusCode);
        Assert.Equal("Private customer", (await owner.GetFromJsonAsync<CustomerResponse>(path))!.Name);
    }

    [Fact]
    public async Task Client_cannot_override_tenant_or_audit_fields()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant);
        var response = await client.PostAsJsonAsync("/api/customers", new
        {
            name = "Acme", tenantId = Guid.NewGuid(), createdAt = "2000-01-01T00:00:00Z"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<CustomerResponse>())!;
        await using var db = fixture.DbContext(tenant);
        var entity = await db.Customers.SingleAsync(customer => customer.Id == result.Id);
        Assert.Equal(tenant, entity.TenantId);
        Assert.True(entity.CreatedAt.Year > 2000);
    }

    [Theory]
    [InlineData("", "valid@example.com", "Lead")]
    [InlineData("   ", "valid@example.com", "Lead")]
    [InlineData("Acme", "not-an-email", "Lead")]
    [InlineData("Acme", "valid@example.com", "Unknown")]
    public async Task Invalid_input_returns_validation_problem(string name, string email, string status)
    {
        using var client = fixture.Client(Guid.NewGuid());
        var response = await client.PostAsJsonAsync("/api/customers", new CustomerInput(name, email, Status: status));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Invalid_custom_fields_and_pagination_are_rejected()
    {
        using var client = fixture.Client(Guid.NewGuid());
        using var fields = JsonDocument.Parse("[]");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/customers",
            new CustomerInput("Acme", CustomFields: fields.RootElement))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/customers?pageSize=101")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/customers?page=0")).StatusCode);
    }

    [Fact]
    public async Task Persistence_rejects_cross_tenant_insert()
    {
        await using var db = fixture.DbContext(Guid.NewGuid());
        db.Customers.Add(Customer.Create(Guid.NewGuid(), "Forbidden"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Detached_spoofed_tenant_cannot_update_or_delete_foreign_row(bool delete)
    {
        var ownerTenant = Guid.NewGuid();
        var customer = Customer.Create(ownerTenant, "Owner");
        await using (var owner = fixture.DbContext(ownerTenant))
        {
            owner.Customers.Add(customer);
            await owner.SaveChangesAsync();
        }

        var attackingTenant = Guid.NewGuid();
        await using (var attacker = fixture.DbContext(attackingTenant))
        {
            var spoof = Customer.Create(attackingTenant, "Hijacked");
            attacker.Entry(spoof).Property(entity => entity.Id).CurrentValue = customer.Id;
            if (delete) attacker.Remove(spoof); else attacker.Update(spoof);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => attacker.SaveChangesAsync());
        }

        await using var verify = fixture.DbContext(ownerTenant);
        Assert.Equal("Owner", (await verify.Customers.SingleAsync(entity => entity.Id == customer.Id)).Name);

    }
}
