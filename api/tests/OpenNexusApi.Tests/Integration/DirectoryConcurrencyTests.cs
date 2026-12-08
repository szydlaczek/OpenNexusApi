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
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Features.Profile;
using OpenNexus.Modules.Directory.Features.Roles;
using OpenNexus.Modules.Directory.Features.Tenants;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexusApi.Tests.Infrastructure;
using Wolverine;

namespace OpenNexusApi.Tests.Integration;

public sealed class DirectoryConcurrencyTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    [Theory]
    [InlineData("tenant")]
    [InlineData("profile")]
    [InlineData("role")]
    [InlineData("membership")]
    public async Task Stale_edits_return_conflict_and_do_not_add_audit_or_source_events(string resource)
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, DirectoryPermissions.All);
        var target = await Target(client, tenant, resource);
        var winner = await Read<JsonElement>(await client.PutAsJsonAsync(target.Path, target.Input(1, "Winner")), HttpStatusCode.OK);
        Assert.Equal(2, winner.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(target.Path, target.Input(1, "Stale"))).StatusCode);
        var current = await client.GetFromJsonAsync<JsonElement>(target.Path);
        if (resource == "profile") current = current.GetProperty("profile");
        Assert.Equal(2, current.GetProperty("version").GetInt64());
        if (resource == "membership") Assert.False(current.GetProperty("isActive").GetBoolean());
        else Assert.Equal("Winner", current.GetProperty(resource == "profile" ? "displayName" : "name").GetString());
        await using var db = fixture.OperationsContext();
        var ids = await db.Audit.Where(e => e.EntityId == target.Id).Select(e => e.Id).ToArrayAsync();
        Assert.Equal(2, ids.Length);
        Assert.Equal(2, await db.Outbox.CountAsync(e => ids.Contains(e.EventId)));
    }

    [Theory]
    [InlineData("tenant")]
    [InlineData("profile")]
    [InlineData("role")]
    [InlineData("membership")]
    public async Task Concurrent_requests_with_one_observed_version_have_one_winner(string resource)
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, DirectoryPermissions.All);
        var target = await Target(client, tenant, resource);
        var results = await Task.WhenAll(client.PutAsJsonAsync(target.Path, target.Input(1, "Winner")),
            client.PutAsJsonAsync(target.Path, target.Input(1, "Other")));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        await using var evidence = fixture.OperationsContext();
        Assert.Equal(2, await evidence.Audit.CountAsync(e => e.EntityId == target.Id));
    }

    [Theory]
    [InlineData("tenant", null)]
    [InlineData("tenant", -1L)]
    [InlineData("tenant", 0L)]
    [InlineData("profile", null)]
    [InlineData("profile", -1L)]
    [InlineData("role", null)]
    [InlineData("role", -1L)]
    [InlineData("role", 0L)]
    [InlineData("membership", null)]
    [InlineData("membership", -1L)]
    [InlineData("membership", 0L)]
    public async Task Missing_or_invalid_versions_are_validation_errors(string resource, long? version)
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, DirectoryPermissions.All);
        var target = await Target(client, tenant, resource);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(target.Path, target.Input(version, "Invalid"))).StatusCode);
        await using var evidence = fixture.OperationsContext();
        Assert.Equal(1, await evidence.Audit.CountAsync(e => e.EntityId == target.Id));
    }

    [Fact]
    public async Task Profile_creation_requires_zero_and_does_not_increment_past_one_or_link_other_issuers()
    {
        var subject = Guid.NewGuid().ToString();
        using var client = fixture.IdentityClient(subject);
        var absent = (await client.GetFromJsonAsync<MeResponse>("/api/me"))!.Profile;
        Assert.Null(absent.Id);
        Assert.Equal(0, absent.Version);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/me", new { displayName = "Missing version" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync("/api/me", new ProfileInput("Missing profile", ExpectedVersion: 1))).StatusCode);
        var created = await Read<ProfileResponse>(await client.PutAsJsonAsync("/api/me", new ProfileInput("First", "first@example.org", 0)), HttpStatusCode.OK);
        Assert.Equal(1, created.Version);
        Assert.Equal("first@example.org", created.Email);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync("/api/me", new ProfileInput("Overwrite", ExpectedVersion: 0))).StatusCode);
        using var otherIssuer = fixture.IdentityClient(subject, issuer: ApiFixture.OtherIssuer);
        Assert.Equal(0, (await otherIssuer.GetFromJsonAsync<MeResponse>("/api/me"))!.Profile.Version);
        var other = await Read<ProfileResponse>(await otherIssuer.PutAsJsonAsync("/api/me", new ProfileInput("Other issuer", ExpectedVersion: 0)), HttpStatusCode.OK);
        Assert.NotEqual(created.Id, other.Id);
        await using var evidence = fixture.OperationsContext();
        Assert.Single(await evidence.Audit.Where(e => e.EntityId == created.Id).ToArrayAsync());
    }

    [Fact]
    public async Task Concurrent_first_profile_requests_create_one_identity_and_one_audit_entry()
    {
        using var client = fixture.IdentityClient(Guid.NewGuid().ToString());
        var results = await Task.WhenAll(client.PutAsJsonAsync("/api/me", new ProfileInput("First", ExpectedVersion: 0)),
            client.PutAsJsonAsync("/api/me", new ProfileInput("Second", ExpectedVersion: 0)));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        var profile = (await client.GetFromJsonAsync<MeResponse>("/api/me"))!.Profile;
        Assert.Equal(1, profile.Version);
        await using var evidence = fixture.OperationsContext();
        Assert.Equal(1, await evidence.Audit.CountAsync(e => e.EntityId == profile.Id));
    }

    [Fact]
    public async Task Role_deletion_requires_the_observed_version_and_retains_existing_guards()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, DirectoryPermissions.All);
        var role = await Post<RoleResponse>(client, "/api/roles", new RoleInput("Unused", []));
        var updated = await Read<RoleResponse>(await client.PutAsJsonAsync($"/api/roles/{role.Id}", new UpdateRoleInput("Renamed", [], 1)), HttpStatusCode.OK);
        Assert.Equal(2, updated.Version);
        foreach (var suffix in new[] { "", "?expectedVersion=0", "?expectedVersion=-1", "?expectedVersion=null", "?expectedVersion=abc", "?expectedVersion=9223372036854775808" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync($"/api/roles/{role.Id}" + suffix)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/roles/{role.Id}?expectedVersion=1")).StatusCode);
        await using (var evidence = fixture.OperationsContext())
            Assert.Equal(2, await evidence.Audit.CountAsync(e => e.EntityId == role.Id));
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/roles/{role.Id}?expectedVersion=2")).StatusCode);
    }

    [Fact]
    public async Task Role_only_membership_changes_increment_once_and_stale_changes_cannot_restore_old_access()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, DirectoryPermissions.All);
        var roleA = await Post<RoleResponse>(client, "/api/roles", new RoleInput("A", []));
        var roleB = await Post<RoleResponse>(client, "/api/roles", new RoleInput("B", []));
        var member = await Post<MembershipResponse>(client, "/api/memberships",
            new CreateMembershipInput(ApiFixture.Issuer, Guid.NewGuid().ToString(), "Member", [roleA.Id]));
        var changed = await Read<MembershipResponse>(await client.PutAsJsonAsync($"/api/memberships/{member.Id}",
            new UpdateMembershipInput(true, [roleB.Id], member.Version)), HttpStatusCode.OK);
        Assert.Equal(2, changed.Version);
        Assert.Equal(roleB.Id, Assert.Single(changed.RoleIds));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/memberships/{member.Id}", new UpdateMembershipInput(true, [roleA.Id], 1))).StatusCode);
        await using var db = fixture.DirectoryContext(tenant);
        Assert.Equal(roleB.Id, (await db.MembershipRoles.SingleAsync(r => r.MembershipId == member.Id)).RoleId);
    }

    [Fact]
    public async Task Provisioner_can_obtain_disabled_unjoined_tenant_version_without_business_access()
    {
        var id = Guid.NewGuid();
        await using (var db = fixture.DirectoryContext(id))
        {
            db.Tenants.Add(Tenant.Create("Unjoined", id));
            await db.SaveChangesAsync();
        }
        using var provisioner = fixture.IdentityClient(ApiFixture.ProvisioningSubject);
        var current = (await provisioner.GetFromJsonAsync<TenantResponse>($"/api/tenants/{id}"))!;
        Assert.Equal(1, current.Version);
        await Read<TenantResponse>(await provisioner.PutAsJsonAsync($"/api/tenants/{id}", new UpdateTenantInput("Disabled", false, 1)), HttpStatusCode.OK);
        var disabled = (await provisioner.GetFromJsonAsync<TenantResponse>($"/api/tenants/{id}"))!;
        Assert.False(disabled.IsActive);
        Assert.Equal(2, disabled.Version);
        using var outsider = fixture.IdentityClient(Guid.NewGuid().ToString(), id);
        using var otherIssuer = fixture.IdentityClient(ApiFixture.ProvisioningSubject, issuer: ApiFixture.OtherIssuer);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/api/tenants/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherIssuer.GetAsync($"/api/tenants/{id}")).StatusCode);
        Assert.Empty((await provisioner.GetFromJsonAsync<PagedResult<TenantResponse>>("/api/tenants"))!.Items);
        var restored = await Read<TenantResponse>(await provisioner.PutAsJsonAsync($"/api/tenants/{id}", new UpdateTenantInput("Restored", true, 2)), HttpStatusCode.OK);
        Assert.Equal(3, restored.Version);
        using var selected = fixture.IdentityClient(ApiFixture.ProvisioningSubject, id);
        Assert.Equal(HttpStatusCode.Forbidden, (await selected.GetAsync("/api/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await selected.GetAsync("/api/customers")).StatusCode);
    }

    [Theory]
    [InlineData("tenant")]
    [InlineData("profile")]
    [InlineData("role")]
    [InlineData("membership")]
    public async Task Ef_concurrency_predicates_independently_reject_stale_saves(string resource)
    {
        var tenantId = Guid.NewGuid();
        using var client = fixture.Client(tenantId, DirectoryPermissions.All);
        var target = await Target(client, tenantId, resource);
        await using var first = fixture.DirectoryContext(tenantId);
        await using var second = fixture.DirectoryContext(tenantId);
        var actor = new DirectoryActor(tenantId, true, DirectoryPermissions.All);
        switch (resource)
        {
            case "tenant":
                var a = await first.Tenants.SingleAsync(e => e.Id == target.Id);
                var b = await second.Tenants.SingleAsync(e => e.Id == target.Id);
                a.Update(1, "First", true, true); b.Update(1, "Second", true, true); break;
            case "profile":
                var c = await first.Users.SingleAsync(e => e.Id == target.Id);
                var d = await second.Users.SingleAsync(e => e.Id == target.Id);
                c.UpdateProfile(1, "First", null); d.UpdateProfile(1, "Second", null); break;
            case "role":
                var e = await first.Roles.SingleAsync(r => r.Id == target.Id);
                var f = await second.Roles.SingleAsync(r => r.Id == target.Id);
                e.Update(1, "First", [], actor); f.Update(1, "Second", [], actor); break;
            default:
                var g = await first.Memberships.Include(m => m.Roles).SingleAsync(m => m.Id == target.Id);
                var h = await second.Memberships.Include(m => m.Roles).SingleAsync(m => m.Id == target.Id);
                g.ChangeAccess(1, false, [], actor, true); h.ChangeAccess(1, false, [], actor, true); break;
        }
        await first.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        await using var evidence = fixture.OperationsContext();
        Assert.Equal(2, await evidence.Audit.CountAsync(e => e.EntityId == target.Id));
    }

    [Fact]
    public async Task Ef_stale_role_delete_cannot_remove_the_updated_record()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, DirectoryPermissions.All);
        var role = await Post<RoleResponse>(client, "/api/roles", new RoleInput("Role", []));
        await using var stale = fixture.DirectoryContext(tenant);
        var original = await stale.Roles.SingleAsync(r => r.Id == role.Id);
        await Read<RoleResponse>(await client.PutAsJsonAsync($"/api/roles/{role.Id}", new UpdateRoleInput("Changed", [], 1)), HttpStatusCode.OK);
        stale.Roles.Remove(original);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        Assert.Equal("Changed", (await client.GetFromJsonAsync<RoleResponse>($"/api/roles/{role.Id}"))!.Name);
    }

    [Fact]
    public async Task Detached_profile_identity_spoofing_cannot_write_another_users_record()
    {
        using var firstClient = fixture.IdentityClient(Guid.NewGuid().ToString());
        var profile = await Read<ProfileResponse>(await firstClient.PutAsJsonAsync("/api/me", new ProfileInput("Protected", ExpectedVersion: 0)), HttpStatusCode.OK);
        await using var db = fixture.DirectoryContext(null);
        var spoof = UserProfile.Create(new UserIdentity(ApiFixture.Issuer, "attacker"), "Injected");
        db.Entry(spoof).Property(p => p.Id).CurrentValue = profile.Id!.Value;
        db.Attach(spoof);
        db.Entry(spoof).Property(p => p.DisplayName).IsModified = true;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        Assert.Equal("Protected", (await firstClient.GetFromJsonAsync<MeResponse>("/api/me"))!.Profile.DisplayName);
    }

    [Fact]
    public async Task Direct_wolverine_calls_validate_versions_after_authorization()
    {
        var tenant = Guid.NewGuid();
        using var granted = fixture.Client(tenant, DirectoryPermissions.All);
        var role = await Post<RoleResponse>(granted, "/api/roles", new RoleInput("Role", []));
        await Authenticated(granted, async bus =>
        {
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<RoleResponse?>(new UpdateRoleCommand(role.Id, new UpdateRoleInput("No version", []))));
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<bool>(new DeleteRoleCommand(role.Id)));
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<ProfileResponse>(new UpdateProfileCommand(new ProfileInput("No version"))));
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<TenantResponse?>(new UpdateTenantCommand(tenant, new UpdateTenantInput("No version", true))));
        });
        using var denied = fixture.Client(tenant, []);
        await Authenticated(denied, async bus =>
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<RoleResponse?>(new UpdateRoleCommand(role.Id, new UpdateRoleInput("Invalid", [])))));
    }

    [Fact]
    public async Task Migration_backfills_all_four_existing_root_types_without_changing_their_identity()
    {
        var databaseName = "dir02_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(fixture.ConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand("CREATE DATABASE \"" + databaseName + "\"", admin))
            await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = databaseName }.ConnectionString;
            var options = new DbContextOptionsBuilder<DirectoryDbContext>().UseNpgsql(connection,
                pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "directory")).Options;
            await using var db = new DirectoryDbContext(options, new FixedTenant(Guid.NewGuid()));
            await db.GetService<IMigrator>().MigrateAsync("20261208144424_SharedAuditOutbox");
            var tenant = Guid.NewGuid(); var user = Guid.NewGuid(); var role = Guid.NewGuid(); var member = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO directory.tenants ("Id","Name","IsActive","CreatedAt","UpdatedAt") VALUES ({tenant},'Existing',true,{now},{now});
                INSERT INTO directory.users ("Id","Issuer","Subject","DisplayName","CreatedAt","UpdatedAt") VALUES ({user},'migration','user','Existing',{now},{now});
                INSERT INTO directory.roles ("Id","TenantId","Name","IsOwner","Permissions","CreatedAt","UpdatedAt") VALUES ({role},{tenant},'Existing',false,ARRAY[]::text[],{now},{now});
                INSERT INTO directory.memberships ("Id","TenantId","UserId","IsActive","CreatedAt","UpdatedAt") VALUES ({member},{tenant},{user},true,{now},{now});
                """);
            await db.Database.MigrateAsync();
            var versions = await db.Database.SqlQueryRaw<long>("""
                SELECT "Version" AS "Value" FROM directory.tenants UNION ALL
                SELECT "Version" AS "Value" FROM directory.users UNION ALL
                SELECT "Version" AS "Value" FROM directory.roles UNION ALL
                SELECT "Version" AS "Value" FROM directory.memberships
                """).ToArrayAsync();
            Assert.Equal(4, versions.Length);
            Assert.All(versions, v => Assert.Equal(1, v));
            Assert.Equal(tenant, await db.Tenants.Select(t => t.Id).SingleAsync());
        }
        finally
        {
            // This database was created above with a test-only GUID name in the isolated container.
            await using var drop = new NpgsqlCommand("DROP DATABASE \"" + databaseName + "\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private sealed record EditTarget(string Path, Guid Id, Func<long?, string, object> Input);
    private static async Task<EditTarget> Target(HttpClient client, Guid tenant, string resource)
    {
        switch (resource)
        {
            case "tenant": return new($"/api/tenants/{tenant}", tenant, (v, name) => new UpdateTenantInput(name, true, v));
            case "profile":
                var me = (await client.GetFromJsonAsync<MeResponse>("/api/me"))!;
                return new("/api/me", me.Profile.Id!.Value, (v, name) => new ProfileInput(name, ExpectedVersion: v));
            case "role":
                var role = await Post<RoleResponse>(client, "/api/roles", new RoleInput("Role", []));
                return new($"/api/roles/{role.Id}", role.Id, (v, name) => new UpdateRoleInput(name, [], v));
            default:
                var member = await Post<MembershipResponse>(client, "/api/memberships",
                    new CreateMembershipInput(ApiFixture.Issuer, Guid.NewGuid().ToString(), "Member", []));
                return new($"/api/memberships/{member.Id}", member.Id, (v, name) => new UpdateMembershipInput(name != "Winner", [], v));
        }
    }
    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
    private static async Task<T> Post<T>(HttpClient client, string path, object input) => await Read<T>(await client.PostAsJsonAsync(path, input), HttpStatusCode.Created);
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
    private sealed record FixedTenant(Guid? TenantId) : ITenantContext;
}
