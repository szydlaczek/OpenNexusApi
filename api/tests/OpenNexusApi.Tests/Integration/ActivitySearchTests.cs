using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenNexus.Modules.Activities.Permissions;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexusApi.Tests.Infrastructure;

namespace OpenNexusApi.Tests.Integration;

public sealed class ActivitySearchFixture : ApiFixture
{
    internal ProbeLogs Logs { get; } = new();
    public ActivitySearchFixture() =>
        ConfigureServices = services => services.AddLogging(b => b.AddProvider(Logs).AddFilter<ProbeLogs>(null, LogLevel.Information));
}

public sealed class ActivitySearchTests(ActivitySearchFixture fixture) : IClassFixture<ActivitySearchFixture>
{
    private const string Route = "/api/activities/search";

    [Fact]
    public async Task Json_pages_match_GET_with_literal_filters_tenant_and_field_access()
    {
        var tenant = Guid.NewGuid();
        var grants = ActivityPermissions.All.Concat(MetadataPermissions.All);
        using var admin = fixture.Client(tenant, grants);
        using var other = fixture.Client(Guid.NewGuid(), grants);
        using var reader = fixture.Client(tenant, [ActivityPermissions.Read]);
        const string term = "Te%_st";
        var cutoff = DateTimeOffset.UnixEpoch;
        async Task Seed(HttpClient client, string subject, string? description = null, string kind = "Task",
            string status = "Planned", int days = 0) =>
            (await client.PostAsJsonAsync("/api/activities", new { subject, description, kind, status,
                dueAt = cutoff.AddDays(days), customFields = new { secret = "hidden", visible = "shown" } })).EnsureSuccessStatusCode();
        await Seed(admin, term, days: -1);
        await Seed(admin, "Description match", term);
        await Seed(other, term);
        await Seed(admin, "TeABCst");
        await Seed(admin, term.ToLowerInvariant());
        await Seed(admin, term, kind: "Call");
        await Seed(admin, term, status: "InProgress");
        await Seed(admin, term, days: 1);
        foreach (var field in new[]
        {
            new CreateFieldInput("activities.activity", "visible", "Text", new("Visible")),
            new CreateFieldInput("activities.activity", "secret", "Text", new("Secret", ReadPermission: ActivityPermissions.Delete))
        }) (await admin.PostAsJsonAsync("/api/custom-field-definitions", field)).EnsureSuccessStatusCode();

        for (var page = 1; page <= 2; page++)
        {
            var expected = await reader.GetFromJsonAsync<JsonElement>($"/api/activities?search=Te%25_st&page={page}&pageSize=1&kind=Task&status=Planned&dueBefore=1970-01-01T00:00:00Z");
            using var response = await reader.PostAsJsonAsync(Route, new { search = $" {term} ", page, pageSize = 1,
                kind = "Task", status = "Planned", dueBefore = cutoff });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(JsonElement.DeepEquals(expected, json));
            Assert.Equal(2, json.GetProperty("totalCount").GetInt32());
            var item = Assert.Single(json.GetProperty("items").EnumerateArray());
            Assert.Equal(page == 1 ? term : "Description match", item.GetProperty("subject").GetString());
            Assert.Equal("shown", item.GetProperty("customFields").GetProperty("visible").GetString());
            Assert.False(item.GetProperty("customFields").TryGetProperty("secret", out _));
        }
    }

    [Fact]
    public async Task Post_keeps_markers_out_of_URL_errors_and_application_logs()
    {
        const string marker = "Needle579812";
        const string label = "Label294027";
        var tenant = Guid.NewGuid();
        using var reader = fixture.Client(tenant, ActivityPermissions.All);
        using var denied = fixture.Client(tenant, [ActivityPermissions.Create]);
        using var anonymous = fixture.Factory.CreateClient();
        (await reader.PostAsJsonAsync("/api/activities", new { subject = marker + label })).EnsureSuccessStatusCode();
        using var logs = new ProbeLogs.Capture(fixture.Logs);
        var body = new { search = marker };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(Route, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.PostAsJsonAsync(Route, body)).StatusCode);
        using var ok = await reader.PostAsJsonAsync(Route, body);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(Route, ok.RequestMessage!.RequestUri!.PathAndQuery);
        Assert.Null(ok.Headers.Location);
        Assert.Contains(label, await ok.Content.ReadAsStringAsync());
        foreach (var invalid in new[] { "{\"search\":\"" + marker + "\"", JsonSerializer.Serialize(new { search = marker.PadRight(201) }),
            JsonSerializer.Serialize(new { search = marker, pageSize = 101 }), JsonSerializer.Serialize(new { kind = marker }) })
        {
            using var error = await reader.PostAsync(Route, new StringContent(invalid, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
            Assert.True(error.Headers.CacheControl?.NoStore);
            Assert.DoesNotContain(marker, await error.Content.ReadAsStringAsync());
        }
        Assert.Contains(logs, e => e.Category == "Microsoft.AspNetCore.Hosting.Diagnostics" && e.Text.Contains("Request starting") && e.Text.Contains(Route));
        Assert.Contains(logs, e => e.Category == "Microsoft.AspNetCore.Hosting.Diagnostics" && e.Text.Contains("Request finished") && e.Text.Contains(Route));
        Assert.Contains(logs, e => e.Category == "Microsoft.EntityFrameworkCore.Database.Command" && e.Text.Contains("activities.activities"));
        foreach (var value in new[] { marker, label, reader.DefaultRequestHeaders.Authorization!.Parameter! })
            Assert.DoesNotContain(true, logs.Select(e => e.Text.Contains(value, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Contract_bounds_JSON_and_excludes_relationship_and_dynamic_filters()
    {
        using var reader = fixture.Client(Guid.NewGuid(), [ActivityPermissions.Read]);
        var defaults = await reader.PostAsJsonAsync(Route, new { });
        Assert.True(JsonElement.DeepEquals(await reader.GetFromJsonAsync<JsonElement>("/api/activities"),
            await defaults.Content.ReadFromJsonAsync<JsonElement>()));
        foreach (var key in new[] { "customerId", "contactId", "customField", "customValue", "tenantId", "unknown" })
            Assert.Equal(HttpStatusCode.BadRequest, (await reader.PostAsJsonAsync(Route, new Dictionary<string, object?> { [key] = null })).StatusCode);
        foreach (var invalid in new object[] { new { page = 0 }, new { page = 1000001 }, new { pageSize = 0 },
            new { status = "invalid" }, new { dueBefore = "bad" }, new { search = 1 } })
            Assert.Equal(HttpStatusCode.BadRequest, (await reader.PostAsJsonAsync(Route, invalid)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await reader.PostAsJsonAsync(Route + "?page=1", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await reader.PostAsync(Route, new StringContent("text"))).StatusCode);
        static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await reader.PostAsync(Route, Json("""{"page":1,"page":2}"""))).StatusCode);
        var boundary = JsonSerializer.Serialize(new { search = new string('Ż', 200), pageSize = 100 }).PadRight(2048);
        Assert.Equal(HttpStatusCode.OK, (await reader.PostAsync(Route, Json(boundary))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await reader.PostAsync(Route, Json(boundary + " "))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await reader.PostAsJsonAsync(Route, new { search = new string('A', 2048) })).StatusCode);
        var api = await reader.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var post = api.GetProperty("paths").GetProperty(Route).GetProperty("post");
        Assert.False(post.TryGetProperty("parameters", out _));
        var schema = post.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        var dto = api.GetProperty("components").GetProperty("schemas").GetProperty(schema.GetProperty("$ref").GetString()!.Split('/').Last());
        Assert.Equal(["dueBefore", "kind", "page", "pageSize", "search", "status"], dto.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
    }
}
