using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Security;
using OpenNexusApi.Tests.Infrastructure;

namespace OpenNexusApi.Tests.Integration;

public sealed class ApiKeyTestClock : TimeProvider
{
    private DateTimeOffset current = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => current;
    public void Advance(TimeSpan span) => current += span;
}
public sealed class ApiKeyFixture : ApiFixture
{
    public ApiKeyTestClock Clock { get; } = new();
    public ApiKeyFixture() { CredentialTime = Clock; EnableOutboxWorker = false; }
}

public sealed partial class ApiKeyTests(ApiKeyFixture fixture) : IClassFixture<ApiKeyFixture>
{
    private const string Keys = "/api/api-keys";
    private static IEnumerable<string> Admin => DirectoryPermissions.All.Concat(CustomerPermissions.All);
    private DateTimeOffset Expires => fixture.Clock.GetUtcNow().AddHours(1);
    private HttpClient Machine(string credential)
    {
        var client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", credential);
        return client;
    }
    private async Task<IssuedApiKeyResponse> Issue(HttpClient admin, params string[] permissions) =>
        await Read<IssuedApiKeyResponse>(await admin.PostAsJsonAsync(Keys, new CreateApiKeyInput("Integration", permissions, Expires)), HttpStatusCode.Created);

    [Fact]
    public async Task Key_business_access_is_scoped_hashed_and_audited_as_a_machine()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(admin, CustomerPermissions.Read, CustomerPermissions.Create);
        Assert.Equal(1, issued.Key.Version); Assert.Equal(1, issued.Key.CredentialVersion);
        Assert.DoesNotContain(issued.Credential, issued.ToString());
        using var machine = Machine(issued.Credential);
        var customer = await Read<CustomerResponse>(await machine.PostAsJsonAsync("/api/customers", new CustomerInput("Machine customer")), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.OK, (await machine.GetAsync($"/api/customers/{customer.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.DeleteAsync($"/api/customers/{customer.Id}?expectedVersion=1")).StatusCode);
        await using var db = fixture.DirectoryContext(tenant);
        var stored = await db.ApiKeys.SingleAsync(k => k.Id == issued.Key.Id);
        Assert.Equal(ApiKeyCredentials.Hash(issued.Credential), stored.SecretHash);
        Assert.NotEqual(issued.Credential, stored.SecretHash);
        await using var customers = fixture.DbContext(tenant);
        Assert.Equal(tenant, (await customers.Customers.SingleAsync()).TenantId);
        await using var evidence = fixture.OperationsContext();
        var entry = await evidence.Audit.SingleAsync(e => e.EntityId == customer.Id);
        Assert.Equal(ApiKeyPrincipal.Issuer, entry.ActorIssuer);
        Assert.Equal(issued.Key.Id.ToString("N"), entry.ActorSubject);
        var all = JsonSerializer.Serialize(await evidence.Audit.Where(e => e.EntityId == customer.Id || e.EntityId == issued.Key.Id).ToArrayAsync());
        Assert.DoesNotContain(issued.Credential, all); Assert.DoesNotContain(stored.SecretHash, all);
        var safe = await admin.GetAsync(Keys + "/" + issued.Key.Id);
        Assert.True(safe.Headers.CacheControl?.NoStore);
        var json = await safe.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secretHash", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(issued.Credential, json);
        Assert.Single((await admin.GetFromJsonAsync<PagedResult<ApiKeyResponse>>(Keys))!.Items);
        var operations = (await machine.GetFromJsonAsync<EntityOperationsResponse>("/api/metadata/entities/customers.customer/operations"))!;
        Assert.True(operations.Operations.Single(o => o.Key == "create").IsGranted);
        Assert.False(operations.Operations.Single(o => o.Key == "delete").IsGranted);
    }

    [Fact]
    public async Task Rotation_revocation_and_expiry_apply_to_the_same_credential_on_the_next_request()
    {
        using var admin = fixture.Client(Guid.NewGuid(), Admin);
        var issued = await Issue(admin, CustomerPermissions.Read);
        using var old = Machine(issued.Credential);
        Assert.Equal(HttpStatusCode.OK, (await old.GetAsync("/api/customers")).StatusCode);
        var rotated = await Read<IssuedApiKeyResponse>(await admin.PostAsJsonAsync(Keys + "/" + issued.Key.Id + "/rotate", new RotateApiKeyInput(Expires, 1)), HttpStatusCode.OK);
        Assert.NotEqual(issued.Credential, rotated.Credential); Assert.Equal(issued.Key.Id, rotated.Key.Id);
        Assert.Equal(2, rotated.Key.Version); Assert.Equal(2, rotated.Key.CredentialVersion);
        Assert.Equal(HttpStatusCode.Unauthorized, (await old.GetAsync("/api/customers")).StatusCode);
        using var current = Machine(rotated.Credential);
        Assert.Equal(HttpStatusCode.OK, (await current.GetAsync("/api/customers")).StatusCode);
        await Read<ApiKeyResponse>(await admin.PostAsJsonAsync(Keys + "/" + issued.Key.Id + "/revoke", new RevokeApiKeyInput(2)), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Unauthorized, (await current.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(Keys + "/" + issued.Key.Id + "/rotate", new RotateApiKeyInput(Expires, 3))).StatusCode);
        var expiring = await Issue(admin, CustomerPermissions.Read);
        using var expired = Machine(expiring.Credential);
        fixture.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.GetAsync("/api/customers")).StatusCode);
        var renewed = await Read<IssuedApiKeyResponse>(await admin.PostAsJsonAsync(Keys + "/" + expiring.Key.Id + "/rotate", new RotateApiKeyInput(Expires, 1)), HttpStatusCode.OK);
        using var live = Machine(renewed.Credential);
        Assert.Equal(HttpStatusCode.OK, (await live.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task Machine_credentials_cannot_use_human_identity_or_admin_endpoints()
    {
        using var admin = fixture.Client(Guid.NewGuid(), Admin);
        var issued = await Issue(admin, CustomerPermissions.Read);
        using var machine = Machine(issued.Credential);
        foreach (var route in new[] { "/api/me", "/api/tenants", Keys, Keys + "/permissions", "/api/roles", "/api/memberships", "/api/audit/me" })
            Assert.Equal(HttpStatusCode.Forbidden, (await machine.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.PostAsJsonAsync(Keys, new CreateApiKeyInput("", [], Expires))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(Keys,
            new CreateApiKeyInput("Escalation", [DirectoryPermissions.ApiKeysManage], Expires))).StatusCode);
    }

    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}
