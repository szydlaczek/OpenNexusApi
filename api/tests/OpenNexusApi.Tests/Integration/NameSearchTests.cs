using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenNexus.Modules.Contacts.PublicContracts;
using OpenNexus.Modules.Customers.PublicContracts;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Platform.Application;
using OpenNexusApi.Tests.Infrastructure;
using Wolverine;
using Xunit.Abstractions;

namespace OpenNexusApi.Tests.Integration;

public sealed class NameSearchFixture : ApiFixture
{
    internal ProbeLogs Logs { get; } = new();
    internal ApiKeyTestClock Clock { get; } = new();
    public NameSearchFixture()
    {
        CredentialTime = Clock;
        EnableOutboxWorker = false;
        ConfigureServices = services => services.AddLogging(b => b.AddProvider(Logs).AddFilter<ProbeLogs>(null, LogLevel.Information));
    }
}

public sealed partial class NameSearchTests(NameSearchFixture fixture, ITestOutputHelper output) : IClassFixture<NameSearchFixture>
{
    private static readonly string[] Grants = ["customers.read", "contacts.read", "customers.create", "contacts.create"];

    private Task<T> Invoke<T>(HttpClient client, Func<IServiceProvider, Task<T>> run) =>
        InvokeSigned(fixture, client, run);

    internal static async Task<T> InvokeSigned<T>(ApiFixture fixture, HttpClient client, Func<IServiceProvider, Task<T>> run)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        var http = new DefaultHttpContext { RequestServices = services };
        accessor.HttpContext = http;
        try
        {
            http.Request.Headers.Authorization = client.DefaultRequestHeaders.Authorization!.ToString();
            var auth = await http.AuthenticateAsync();
            Assert.True(auth.Succeeded);
            http.User = auth.Principal!;
            return await run(services);
        }
        finally { accessor.HttpContext = previous; }
    }

    private Task<SearchPage> Search(HttpClient client, SearchQuery query) =>
        Invoke(client, sp => sp.GetRequiredService<IMessageBus>().InvokeAsync<SearchPage>(query));

    private static async Task Seed(HttpClient client)
    {
        const string email = "hidden@example.test";
        (await client.PostAsJsonAsync("/api/customers", new { name = "Atlas", email })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/contacts", new { firstName = "Atlas", lastName = "%_", email })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Pages_count_only_visible_names_in_uuid_order_without_writes()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, Grants);
        using var other = fixture.Client(Guid.NewGuid(), Grants);
        await Seed(client);
        await Seed(client);
        await Seed(other);
        await using var db = fixture.OperationsContext();
        async Task<(int, int, int)> Counts() => (await db.Audit.CountAsync(), await db.Outbox.CountAsync(),
            await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM wolverine.wolverine_outgoing_envelopes").SingleAsync());
        var before = await Counts();
        using var logs = new ProbeLogs.Capture(fixture.Logs);
        var all = await Search(client, new(" Atlas ", 50));
        Assert.Equal(4, all.Total);
        Assert.Null(all.NextCursor);
        Assert.Equal(["Atlas", "Atlas", "Atlas %_", "Atlas %_"], all.Items.Select(i => i.Label));
        Assert.DoesNotContain("hidden", JsonSerializer.Serialize(all));
        Assert.Equal(0, (await Search(client, new("hidden"))).Total);
        Assert.Equal(2, (await Search(client, new("%_"))).Total);
        Assert.Equal(0, (await Search(client, new("atlas"))).Total);
        await using var customers = fixture.DbContext(tenant);
        await using var contacts = fixture.ContactsContext(tenant);
        var ids = (await customers.Customers.OrderBy(c => c.Id).Select(c => c.Id).ToListAsync())
            .Concat(await contacts.Contacts.OrderBy(c => c.Id).Select(c => c.Id).ToListAsync());
        Assert.Equal(ids, all.Items.Select(i => i.Id));
        var start = System.Diagnostics.Stopwatch.StartNew();
        string? cursor = null;
        foreach (var expected in all.Items)
        {
            var page = await Search(client, new("Atlas", 1, cursor));
            var navigation = await Search(client, new("Atlas", 1, cursor, IncludeTotal: false));
            Assert.Null(navigation.Total);
            Assert.Equal(page.Items, navigation.Items);
            Assert.Equal(page.NextCursor != null, navigation.NextCursor != null);
            if (cursor is not null) Assert.DoesNotContain(logs, entry => entry.Text.Contains(cursor));
            Assert.Equal(4, page.Total);
            Assert.Equal(expected, Assert.Single(page.Items));
            // Cross modes on each step. Protected bytes vary, the continuation position must agree.
            cursor = expected.Kind == "Customer" ? navigation.NextCursor : page.NextCursor;
        }
        output.WriteLine($"Four pairs of signed pages: {start.ElapsedMilliseconds} ms");
        Assert.Null(cursor);
        Assert.Equal(before, await Counts());
        Assert.DoesNotContain(logs, entry => entry.Text.Contains("Atlas") || entry.Text.Contains("hidden@example.test"));
        foreach (var source in new[] { "customers.customers", "contacts.contacts" })
            Assert.Contains(logs, entry => entry.Text.Contains(source) && entry.Text.Contains("LIMIT") &&
                entry.Text.Contains("TenantId") && !entry.Text.Contains("Email"));
    }

    [Fact]
    public async Task Anonymous_navigation_is_denied_before_validation_or_database_reads()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var logs = new ProbeLogs.Capture(fixture.Logs);
        await Assert.ThrowsAsync<AuthenticationRequiredException>(() =>
            bus.InvokeAsync<SearchPage>(new SearchQuery("x", IncludeTotal: false)));
        Assert.DoesNotContain(logs, entry => entry.Category == "Microsoft.EntityFrameworkCore.Database.Command");
        using var client = fixture.Client(Guid.NewGuid(), Grants);
        await Search(client, new("Atlas", IncludeTotal: false));
        Assert.Contains(logs, entry => entry.Text.Contains("customers.customers") && entry.Text.Contains("LIMIT"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Same_bearer_and_cursor_recheck_grants_and_membership(bool includeTotal)
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, Grants);
        await Seed(client);
        await Seed(client);
        var first = await Search(client, new("Atlas", 1, IncludeTotal: includeTotal));
        var id = Assert.Single(first.Items).Id;
        var next = new SearchQuery("Atlas", 1, Assert.IsType<string>(first.NextCursor), includeTotal);
        await using var directory = fixture.DirectoryContext(tenant);
        var member = await directory.Memberships.Include(m => m.Roles).ThenInclude(a => a.Role).SingleAsync();
        var role = member.Roles.Single().Role;
        var actor = new DirectoryActor(tenant, false, Grants);
        role.Update(role.Version, role.Name, ["contacts.read"], actor);
        await directory.SaveChangesAsync();
        var page = await Search(client, next);
        Assert.Equal(includeTotal ? 2L : (long?)null, page.Total);
        Assert.Equal("Contact", Assert.Single(page.Items).Kind);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/customers/{id}")).StatusCode);
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() => Invoke(client,
            sp => sp.GetRequiredService<ICustomerNameSearch>().FindAsync("x", null, 52, default)));
        role.Update(role.Version, role.Name, [], actor);
        await directory.SaveChangesAsync();
        var empty = await Search(client, next);
        Assert.Empty(empty.Items);
        Assert.Equal(includeTotal ? 0L : (long?)null, empty.Total);
        Assert.Null(empty.NextCursor);
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() => Invoke(client,
            sp => sp.GetRequiredService<IContactNameSearch>().FindAsync("Atlas", null, 1, default)));
        member.ChangeAccess(member.Version, false, [role], actor, false);
        await directory.SaveChangesAsync();
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() => Search(client, new("x", IncludeTotal: includeTotal)));
    }

    [Fact]
    public async Task Reject_invalid_or_replayed_cursors_and_bound_source_reads()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, Grants);
        using var peer = fixture.Client(tenant, Grants);
        using var foreign = fixture.Client(Guid.NewGuid(), Grants);
        await Seed(client);
        var cursor = Assert.IsType<string>((await Search(client, new("Atlas", 1))).NextCursor);
        Assert.InRange(cursor.Length, 1, 1024);
        var next = new SearchQuery("Atlas", 1, cursor);
        await Assert.ThrowsAsync<ValidationException>(() => Search(peer, next));
        await Assert.ThrowsAsync<ValidationException>(() => Search(foreign, next));
        foreach (var invalid in new[] { next with { Term = "Other" }, next with { Limit = 2 },
            next with { Cursor = cursor[1..] }, new SearchQuery("x"), new("Atlas", 51), new("Atlas", 0) })
            await Assert.ThrowsAsync<ValidationException>(() => Search(client, invalid));
        await Assert.ThrowsAsync<ValidationException>(() => Invoke(client,
            sp => sp.GetRequiredService<IContactNameSearch>().FindAsync("Atlas", null, 52, default)));
        var count = await Invoke(client, sp => sp.GetRequiredService<ICustomerNameSearch>().FindAsync("Atlas", null, 0, default));
        Assert.Empty(count.Items);
        Assert.Equal(1, count.Total);
        fixture.Clock.Advance(TimeSpan.FromMinutes(15));
        await Assert.ThrowsAsync<ValidationException>(() => Search(client, next));
    }

    [Fact]
    public async Task Blocked_second_source_aborts_the_page_and_later_reads_see_edits_and_deletes()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, [.. Grants, "customers.update", "contacts.delete"]);
        await Seed(client);
        var initial = await Search(client, new("Atlas"));
        Assert.Equal(2, initial.Total);
        await using var db = fixture.ContactsContext(tenant);
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE contacts.contacts IN ACCESS EXCLUSIVE MODE");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Search(client, new("Atlas")).WaitAsync(TimeSpan.FromSeconds(20)));
            using var timeout = await client.PostAsJsonAsync(Route, new { term = "Atlas" });
            Assert.Equal(HttpStatusCode.GatewayTimeout, timeout.StatusCode);
            Assert.True(timeout.Headers.CacheControl?.NoStore);
            Assert.DoesNotContain("Atlas", await timeout.Content.ReadAsStringAsync());
        }
        (await client.PutAsJsonAsync($"/api/customers/{initial.Items[0].Id}",
            new { name = "Renamed", expectedVersion = 1 })).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/api/contacts/{initial.Items[1].Id}?expectedVersion=1")).EnsureSuccessStatusCode();
        Assert.Equal(0, (await Search(client, new("Atlas"))).Total);
        Assert.Equal("Renamed", Assert.Single((await Search(client, new("Renamed"))).Items).Label);
    }

    [Fact]
    public async Task Verified_machine_with_read_grants_cannot_search()
    {
        using var admin = fixture.Client(Guid.NewGuid(), DirectoryPermissions.All.Concat(Grants));
        var response = await admin.PostAsJsonAsync("/api/api-keys", new CreateApiKeyInput("Search test",
            ["customers.read", "contacts.read"], fixture.Clock.GetUtcNow().AddHours(1)));
        var key = await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<IssuedApiKeyResponse>();
        using var machine = fixture.Factory.CreateClient();
        machine.DefaultRequestHeaders.Authorization = new("ApiKey", key!.Credential);
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.PostAsJsonAsync("/api/search", new { term = "Atlas" })).StatusCode);
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() => Search(machine, new("Atlas")));
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() => Search(machine, new("Atlas", IncludeTotal: false)));
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() => Invoke(machine,
            sp => sp.GetRequiredService<ICustomerNameSearch>().FindAsync("Atlas", null, 1, default)));
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() => Invoke(machine,
            sp => sp.GetRequiredService<IContactNameSearch>().FindAsync("Atlas", null, 1, default)));
    }
}
