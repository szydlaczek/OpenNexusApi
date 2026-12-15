using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Directory.Domain;
using OpenNexusApi.Tests.Infrastructure;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class NameSearchTests
{
    private const string Route = "/api/search";

    private static async Task<JsonElement> Page(HttpClient client, object body)
    {
        using var response = await client.PostAsJsonAsync(Route, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["items", "nextCursor"], json.EnumerateObject().Select(p => p.Name).Order());
        foreach (var item in json.GetProperty("items").EnumerateArray())
        {
            Assert.Equal(["id", "kind", "label"], item.EnumerateObject().Select(p => p.Name).Order());
            Assert.NotEqual(Guid.Empty, item.GetProperty("id").GetGuid());
        }
        return json;
    }

    [Fact]
    public async Task Http_search_limits_results_to_current_grants_and_tenant_without_logging_values()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, Grants);
        using var foreign = fixture.Client(Guid.NewGuid(), Grants);
        const string term = "Needle739";
        const string label = "LabelMarker422";
        (await client.PostAsJsonAsync("/api/customers", new { name = term + label })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/contacts", new { firstName = term, lastName = label })).EnsureSuccessStatusCode();
        (await foreign.PostAsJsonAsync("/api/customers", new { name = term + "Foreign" })).EnsureSuccessStatusCode();
        using var customers = fixture.Client(tenant, ["customers.read"]);
        using var contacts = fixture.Client(tenant, ["contacts.read"]);
        using var neither = fixture.Client(tenant, []);
        using var logs = new ProbeLogs.Capture(fixture.Logs);
        var first = await Page(client, new { term, limit = 1 });
        Assert.Equal("Customer", Assert.Single(first.GetProperty("items").EnumerateArray()).GetProperty("kind").GetString());
        var cursor = Assert.IsType<string>(first.GetProperty("nextCursor").GetString());
        var next = new { term, cursor, limit = 1 };
        var last = await Page(client, next);
        Assert.Equal(term + " " + label, Assert.Single(last.GetProperty("items").EnumerateArray()).GetProperty("label").GetString());
        Assert.Null(last.GetProperty("nextCursor").GetString());
        foreach (var (reader, kind) in new[] { (customers, "Customer"), (contacts, "Contact") })
        {
            var page = await Page(reader, new { term });
            var item = Assert.Single(page.GetProperty("items").EnumerateArray());
            Assert.Equal(kind, item.GetProperty("kind").GetString());
            Assert.Contains(label, item.GetProperty("label").GetString());
            Assert.Null(page.GetProperty("nextCursor").GetString());
        }
        Assert.Empty((await Page(neither, new { term })).GetProperty("items").EnumerateArray());
        Assert.Empty((await Page(client, new { term = "Foreign" })).GetProperty("items").EnumerateArray());
        foreach (var other in new[] { foreign, contacts })
            Assert.Equal(HttpStatusCode.BadRequest, (await other.PostAsJsonAsync(Route, next)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Route, next with { limit = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Route, next with { cursor = cursor[1..] })).StatusCode);
        using var malformed = new StringContent("{\"term\":\"" + term + "\",", Encoding.UTF8, "application/json");
        using var error = await client.PostAsync(Route, malformed);
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.DoesNotContain(term, await error.Content.ReadAsStringAsync());
        Assert.Contains(logs, e => e.Category == "Microsoft.AspNetCore.Hosting.Diagnostics" && e.Text.Contains("Request starting") && e.Text.Contains(Route));
        Assert.Contains(logs, e => e.Category == "Microsoft.AspNetCore.Hosting.Diagnostics" && e.Text.Contains("Request finished") && e.Text.Contains(Route));
        foreach (var table in new[] { "customers.customers", "contacts.contacts" })
        {
            var queries = logs.Where(e => e.Category == "Microsoft.EntityFrameworkCore.Database.Command" && e.Text.Contains(table)).ToList();
            Assert.NotEmpty(queries);
            Assert.All(queries, e => Assert.Contains("LIMIT", e.Text));
        }
        foreach (var marker in new[] { term, label, cursor, client.DefaultRequestHeaders.Authorization!.Parameter! })
            Assert.DoesNotContain(true, logs.Select(e => e.Text.Contains(marker, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Http_cursor_is_bound_to_tenant_even_when_actor_and_grants_match()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        using var first = fixture.Client(a, Grants);
        await using var directory = fixture.DirectoryContext(a);
        var subject = await directory.Memberships.Select(m => m.User.Subject).SingleAsync();
        await using (var other = fixture.DirectoryContext(b))
        {
            var user = await other.Users.SingleAsync(u => u.Issuer == ApiFixture.Issuer && u.Subject == subject);
            other.Tenants.Add(Tenant.Create("Second tenant", b));
            var actor = new DirectoryActor(b, false, Grants);
            var role = Role.Create(b, "Reader", Grants, actor);
            other.Memberships.Add(Membership.Create(b, user, [role], actor));
            await other.SaveChangesAsync();
        }
        using var second = fixture.IdentityClient(subject, b);
        await Seed(first);
        const string name = "Atlas Łódź";
        (await second.PostAsJsonAsync("/api/customers", new { name })).EnsureSuccessStatusCode();
        var cursor = (await Page(first, new { term = "Atlas", limit = 1 })).GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var own = await Page(second, new { term = "Atlas", limit = 1 });
        Assert.Equal(name, Assert.Single(own.GetProperty("items").EnumerateArray()).GetProperty("label").GetString());
        Assert.Null(own.GetProperty("nextCursor").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await second.PostAsJsonAsync(Route, new { term = "Atlas", limit = 1, cursor })).StatusCode);
        Assert.Single((await Page(second, new { term = " Łódź " })).GetProperty("items").EnumerateArray());
        foreach (var term in new[] { "łódź", "Lodz" })
            Assert.Empty((await Page(second, new { term })).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Http_search_rechecks_same_bearer_and_cursor_after_revocation()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, Grants);
        await Seed(client);
        await Seed(client);
        var first = await Page(client, new { term = "Atlas", limit = 1 });
        var next = new { term = "Atlas", limit = 1, cursor = Assert.IsType<string>(first.GetProperty("nextCursor").GetString()) };
        Assert.Equal("Customer", (await Page(client, next)).GetProperty("items")[0].GetProperty("kind").GetString());
        await using var directory = fixture.DirectoryContext(tenant);
        var member = await directory.Memberships.Include(m => m.Roles).ThenInclude(a => a.Role).SingleAsync();
        var role = member.Roles.Single().Role;
        var actor = new DirectoryActor(tenant, false, Grants);
        role.Update(role.Version, role.Name, ["contacts.read"], actor);
        await directory.SaveChangesAsync();
        Assert.Equal("Contact", (await Page(client, next)).GetProperty("items")[0].GetProperty("kind").GetString());
        member.ChangeAccess(member.Version, false, [role], actor, false);
        await directory.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Route, next)).StatusCode);
    }

    [Fact]
    public async Task Http_search_requires_bearer_bounds_json_and_documents_navigation_only()
    {
        using var anonymous = fixture.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(Route, new { term = "Atlas" })).StatusCode);
        using var client = fixture.Client(Guid.NewGuid(), Grants);
        foreach (var body in new object[] { new { }, new { term = "x" }, new { term = new string('x', 101) },
            new { term = "ok", limit = 0 }, new { term = "ok", limit = 51 }, new { term = "ok", cursor = new string('A', 1025) },
            new { term = "ok", includeTotal = true }, new { term = "ok", tenantId = Guid.NewGuid() } })
        {
            var response = await client.PostAsJsonAsync(Route, body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }
        await Page(client, new { term = new string('A', 100), limit = 50 });
        var boundary = """{"term":"ok"}""".PadRight(8192);
        using var exact = new StringContent(boundary, Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(Route, exact)).StatusCode);
        using var oversized = new StringContent(boundary + " ", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.PostAsync(Route, oversized)).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await client.PostAsJsonAsync(Route, new { term = new string('A', 8192) })).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await client.PostAsync(Route, new StringContent("text"))).StatusCode);
        using var doc = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var post = doc.RootElement.GetProperty("paths").GetProperty(Route).GetProperty("post");
        Assert.Equal("SearchNames", post.GetProperty("operationId").GetString());
        var schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");
        static IEnumerable<string> Fields(JsonElement schema) =>
            schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order();
        Assert.Equal(["cursor", "limit", "term"], Fields(schemas.GetProperty("SearchInput")));
        Assert.Equal(["items", "nextCursor"], Fields(schemas.GetProperty("SearchResponse")));
        Assert.Equal(["id", "kind", "label"], Fields(schemas.GetProperty("SearchHit")));
    }
}
