using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Features.ApiKeys;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;
using OpenNexusApi.Tests.Infrastructure;
using Wolverine;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class ApiKeyTests
{
    [Theory]
    [InlineData("role", HttpStatusCode.Forbidden)]
    [InlineData("membership", HttpStatusCode.Unauthorized)]
    [InlineData("tenant", HttpStatusCode.Unauthorized)]
    public async Task Current_sponsor_and_tenant_access_bound_the_same_credential(string change, HttpStatusCode expected)
    {
        var tenant = Guid.NewGuid(); using var sponsor = fixture.Client(tenant, Admin); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(sponsor, CustomerPermissions.Read);
        using var machine = Machine(issued.Credential);
        Assert.Equal(HttpStatusCode.OK, (await machine.GetAsync("/api/customers")).StatusCode);
        var member = (await admin.GetFromJsonAsync<MembershipResponse>($"/api/memberships/{issued.Key.SponsorMembershipId}"))!;
        if (change == "role")
        {
            var role = (await admin.GetFromJsonAsync<RoleResponse>($"/api/roles/{Assert.Single(member.RoleIds)}"))!;
            await Read<RoleResponse>(await admin.PutAsJsonAsync($"/api/roles/{role.Id}", new UpdateRoleInput(role.Name,
                role.Permissions.Where(p => p != CustomerPermissions.Read).ToArray(), role.Version)), HttpStatusCode.OK);
        }
        else if (change == "membership")
            await Read<MembershipResponse>(await admin.PutAsJsonAsync($"/api/memberships/{member.Id}", new UpdateMembershipInput(false, member.RoleIds, member.Version)), HttpStatusCode.OK);
        else
            await Read<TenantResponse>(await admin.PutAsJsonAsync($"/api/tenants/{tenant}", new UpdateTenantInput("Disabled", false, 1)), HttpStatusCode.OK);
        Assert.Equal(expected, (await machine.GetAsync("/api/customers")).StatusCode);
        await Evidence(issued.Key.Id, 1);
    }

    [Fact]
    public async Task Updating_scopes_changes_access_without_replacing_the_secret_and_cannot_extend_expiry()
    {
        using var admin = fixture.Client(Guid.NewGuid(), Admin);
        var issued = await Issue(admin, CustomerPermissions.Read, CustomerPermissions.Create);
        var persisted = (await admin.GetFromJsonAsync<ApiKeyResponse>(Keys + "/" + issued.Key.Id))!;
        using var machine = Machine(issued.Credential);
        Assert.Equal(HttpStatusCode.Created, (await machine.PostAsJsonAsync("/api/customers", new CustomerInput("Before"))).StatusCode);
        var updated = await Read<ApiKeyResponse>(await admin.PutAsJsonAsync(Keys + "/" + issued.Key.Id,
            new { name = "Reader", permissions = new[] { CustomerPermissions.Read }, expectedVersion = 1, expiresAt = Expires.AddYears(10) }), HttpStatusCode.OK);
        Assert.Equal(2, updated.Version); Assert.Equal(1, updated.CredentialVersion);
        Assert.Equal(persisted.ExpiresAt, updated.ExpiresAt);
        Assert.Equal(HttpStatusCode.OK, (await machine.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.PostAsJsonAsync("/api/customers", new CustomerInput("Denied"))).StatusCode);
        await Evidence(issued.Key.Id, 2);
    }

    [Fact]
    public async Task Tenant_scope_and_sponsor_are_server_owned_and_foreign_records_remain_hidden()
    {
        var tenant = Guid.NewGuid(); var foreignTenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, Admin); using var other = fixture.Client(foreignTenant, Admin);
        var foreignKey = await Issue(other, CustomerPermissions.Read);
        var foreignCustomer = await Read<CustomerResponse>(await other.PostAsJsonAsync("/api/customers", new CustomerInput("Foreign")), HttpStatusCode.Created);
        var issued = await Read<IssuedApiKeyResponse>(await admin.PostAsJsonAsync(Keys, new
        {
            name = "Scoped", permissions = new[] { CustomerPermissions.Read, CustomerPermissions.Create }, expiresAt = Expires,
            tenantId = foreignTenant, sponsorMembershipId = foreignKey.Key.SponsorMembershipId, version = 99, credentialVersion = 99, secretHash = "client-digest"
        }), HttpStatusCode.Created);
        Assert.Equal(1, issued.Key.Version); Assert.NotEqual(foreignKey.Key.SponsorMembershipId, issued.Key.SponsorMembershipId);
        using var machine = Machine(issued.Credential);
        machine.DefaultRequestHeaders.Add("X-Tenant-Id", foreignTenant.ToString());
        var created = await Read<CustomerResponse>(await machine.PostAsJsonAsync("/api/customers", new { name = "Own", tenantId = foreignTenant }), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.NotFound, (await machine.GetAsync($"/api/customers/{foreignCustomer.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(Keys + "/" + foreignKey.Key.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync(Keys + "/" + foreignKey.Key.Id + "/revoke", new RevokeApiKeyInput(1))).StatusCode);
        await using var db = fixture.DbContext(tenant);
        Assert.Equal(tenant, (await db.Customers.SingleAsync(c => c.Id == created.Id)).TenantId);
    }

    [Theory]
    [InlineData("past")]
    [InlineData("far")]
    [InlineData("unknown")]
    [InlineData("admin")]
    [InlineData("duplicate")]
    [InlineData("null")]
    public async Task Invalid_key_inputs_create_no_credentials_or_evidence(string invalid)
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var grants = invalid switch { "unknown" => new[] { "future.unknown" }, "admin" => new[] { DirectoryPermissions.RolesManage },
            "duplicate" => new[] { CustomerPermissions.Read, CustomerPermissions.Read }, "null" => null, _ => new[] { CustomerPermissions.Read } };
        var expiry = invalid == "past" ? fixture.Clock.GetUtcNow() : invalid == "far" ? fixture.Clock.GetUtcNow().AddDays(366) : Expires;
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(Keys, new { name = "Invalid", permissions = grants, expiresAt = expiry })).StatusCode);
        await using var db = fixture.DirectoryContext(tenant);
        Assert.Empty(await db.ApiKeys.ToArrayAsync());
        await using var evidence = fixture.OperationsContext();
        Assert.False(await evidence.Audit.AnyAsync(e => e.TenantId == tenant && e.EntityType == "directory.apikey"));
    }

    [Fact]
    public async Task Administrators_cannot_grant_or_control_keys_beyond_their_current_business_access()
    {
        var tenant = Guid.NewGuid(); using var owner = fixture.Client(tenant, Admin);
        using var limited = fixture.Client(tenant, DirectoryPermissions.All.Concat([CustomerPermissions.Read]));
        var strong = await Issue(owner, CustomerPermissions.Read, CustomerPermissions.Delete);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.PostAsJsonAsync(Keys, new CreateApiKeyInput("Escalation", [CustomerPermissions.Delete], Expires))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.PutAsJsonAsync(Keys + "/" + strong.Key.Id, new UpdateApiKeyInput("Stripped", [CustomerPermissions.Read], 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.PostAsJsonAsync(Keys + "/" + strong.Key.Id + "/rotate", new RotateApiKeyInput(Expires, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.PostAsJsonAsync(Keys + "/" + strong.Key.Id + "/revoke", new RevokeApiKeyInput(1))).StatusCode);
        var eligible = (await limited.GetFromJsonAsync<string[]>(Keys + "/permissions"))!;
        Assert.Equal(CustomerPermissions.Read, Assert.Single(eligible));
        await Evidence(strong.Key.Id, 1);
    }

    [Fact]
    public async Task Malformed_wrong_mixed_and_query_credentials_do_not_fall_back_to_another_identity()
    {
        using var admin = fixture.Client(Guid.NewGuid(), Admin);
        var issued = await Issue(admin, CustomerPermissions.Read);
        foreach (var header in new[] { "ApiKey", "ApiKey invalid", "ApiKey " + issued.Credential + "x",
                     "ApiKey " + ApiKeyCredentials.Generate(Guid.NewGuid()), "ApiKey " + ApiKeyCredentials.Generate(issued.Key.Id), "Bearer " + issued.Credential })
        {
            using var invalid = fixture.Factory.CreateClient();
            invalid.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", header);
            Assert.Equal(HttpStatusCode.Unauthorized, (await invalid.GetAsync("/api/customers")).StatusCode);
        }
        using var mixed = fixture.Factory.CreateClient();
        mixed.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", new[] { admin.DefaultRequestHeaders.Authorization!.ToString(), "ApiKey " + issued.Credential });
        Assert.Equal(HttpStatusCode.Unauthorized, (await mixed.GetAsync("/api/customers")).StatusCode);
        using var query = fixture.Factory.CreateClient();
        query.DefaultRequestHeaders.Add("X-API-Key", issued.Credential);
        Assert.Equal(HttpStatusCode.Unauthorized, (await query.GetAsync("/api/customers?apiKey=" + issued.Credential)).StatusCode);
        using var forged = fixture.ClientWithClaims([new Claim("tenant_id", Guid.NewGuid().ToString()),
            new Claim("opennexus:credential-generation", "1"), new Claim("authentication_type", ApiKeyPrincipal.AuthenticationType),
            new Claim("permission", CustomerPermissions.Read)]);
        Assert.Equal(HttpStatusCode.Forbidden, (await forged.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task Stored_admin_grant_tampering_is_ignored_and_a_sponsored_key_is_never_an_owner()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(admin, CustomerPermissions.Read);
        await using (var db = fixture.DirectoryContext(tenant))
        {
            var key = await db.ApiKeys.SingleAsync(k => k.Id == issued.Key.Id);
            db.Entry(key).Property("_permissions").CurrentValue = new[] { CustomerPermissions.Read, DirectoryPermissions.RolesManage, DirectoryPermissions.ApiKeysManage };
            await db.SaveChangesAsync();
        }
        using var machine = Machine(issued.Credential);
        Assert.Equal(HttpStatusCode.OK, (await machine.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.PostAsJsonAsync("/api/roles", new RoleInput("Injected", []))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.PostAsJsonAsync(Keys, new CreateApiKeyInput("Injected", [], Expires))).StatusCode);
        await Authenticated(machine, "ApiKey", async (bus, scope, principal) =>
        {
            var access = await scope.GetRequiredService<IUserAccessService>().GetAccessAsync(principal, tenant, default);
            Assert.False(access.IsOwner); Assert.Equal(CustomerPermissions.Read, Assert.Single(access.Permissions));
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<IssuedApiKeyResponse>(new CreateApiKeyCommand(new CreateApiKeyInput("", [], Expires))));
        });
    }

    [Fact]
    public async Task Direct_wolverine_calls_apply_human_boundaries_access_then_validation()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        await Authenticated(admin, "Bearer", async (bus, _, _) =>
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<IssuedApiKeyResponse>(new CreateApiKeyCommand(new CreateApiKeyInput("", [], Expires)))));
        using var denied = fixture.Client(tenant, [CustomerPermissions.Read]);
        await Authenticated(denied, "Bearer", async (bus, _, _) =>
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<IssuedApiKeyResponse>(new CreateApiKeyCommand(new CreateApiKeyInput("", [], Expires)))));
        var key = await Issue(admin, CustomerPermissions.Read);
        using var machine = Machine(key.Credential);
        await Authenticated(machine, "ApiKey", async (bus, _, _) =>
        {
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<MeResponse>(new OpenNexus.Modules.Directory.Features.Profile.GetMeQuery()));
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<IssuedApiKeyResponse>(new CreateApiKeyCommand(new CreateApiKeyInput("", [], Expires))));
        });
    }

    [Fact]
    public async Task Concurrent_rotations_and_stale_mutations_have_one_winner_without_extra_events()
    {
        using var admin = fixture.Client(Guid.NewGuid(), Admin);
        var issued = await Issue(admin, CustomerPermissions.Read);
        var path = Keys + "/" + issued.Key.Id;
        var replies = await Task.WhenAll(admin.PostAsJsonAsync(path + "/rotate", new RotateApiKeyInput(Expires, 1)),
            admin.PostAsJsonAsync(path + "/rotate", new RotateApiKeyInput(Expires, 1)));
        var winner = await Read<IssuedApiKeyResponse>(Assert.Single(replies, r => r.StatusCode == HttpStatusCode.OK), HttpStatusCode.OK);
        Assert.Single(replies, r => r.StatusCode == HttpStatusCode.Conflict);
        using var machine = Machine(winner.Credential);
        Assert.Equal(HttpStatusCode.OK, (await machine.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync(path, new UpdateApiKeyInput("Stale", [], 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(path + "/revoke", new RevokeApiKeyInput(1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(path + "/rotate", new RotateApiKeyInput(Expires))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(path, new UpdateApiKeyInput("Missing version", []))).StatusCode);
        await Evidence(issued.Key.Id, 2);
    }

    [Fact]
    public async Task Foreign_sponsor_fk_and_cross_tenant_detached_writes_are_independently_blocked()
    {
        var tenant = Guid.NewGuid(); var foreignTenant = Guid.NewGuid();
        using var owner = fixture.Client(tenant, Admin); using var other = fixture.Client(foreignTenant, Admin);
        var original = await Issue(owner, CustomerPermissions.Read); var foreign = await Issue(other, CustomerPermissions.Read);
        await using (var db = fixture.DirectoryContext(tenant))
        {
            var invalid = ApiKey.Create(tenant, Guid.NewGuid(), foreign.Key.SponsorMembershipId, "Invalid sponsor", [CustomerPermissions.Read],
                ApiKeyCredentials.Hash(ApiKeyCredentials.Generate(Guid.NewGuid())), Expires, fixture.Clock.GetUtcNow(),
                new DirectoryActor(tenant, false, CustomerPermissions.All), CustomerPermissions.All);
            db.ApiKeys.Add(invalid);
            var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal("23503", Assert.IsType<PostgresException>(failure.InnerException).SqlState);
        }
        foreach (var delete in new[] { false, true })
        {
            await using var attacker = fixture.DirectoryContext(foreignTenant);
            var spoof = ApiKey.Create(foreignTenant, original.Key.Id, foreign.Key.SponsorMembershipId, "Injected", [CustomerPermissions.Read],
                new string('a', 64), Expires, fixture.Clock.GetUtcNow(), new DirectoryActor(foreignTenant, false, CustomerPermissions.All), CustomerPermissions.All);
            if (delete) attacker.Remove(spoof); else attacker.Update(spoof);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => attacker.SaveChangesAsync());
        }
        await Evidence(original.Key.Id, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inflight_key_creation_or_rotation_reloads_grants_after_waiting_for_the_tenant_lock(bool rotate)
    {
        var tenant = Guid.NewGuid(); using var sponsor = fixture.Client(tenant, Admin);
        var me = (await sponsor.GetFromJsonAsync<MeResponse>("/api/me"))!;
        var membership = (await sponsor.GetFromJsonAsync<PagedResult<MembershipResponse>>("/api/memberships"))!.Items.Single(m => m.UserId == me.Profile.Id);
        var issued = rotate ? await Issue(sponsor, CustomerPermissions.Read) : null;
        var authorized = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var original = services.Single(d => d.ServiceType == typeof(IUserAccessService));
            services.Remove(original);
            services.AddScoped<IUserAccessService>(provider => new SignallingAccess(
                (IUserAccessService)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!), me.Profile.Subject, authorized));
        }));
        using var gated = factory.CreateClient(); gated.DefaultRequestHeaders.Authorization = sponsor.DefaultRequestHeaders.Authorization;
        await using var db = fixture.DirectoryContext(tenant);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Tenants.FromSqlInterpolated($"SELECT * FROM directory.tenants WHERE \"Id\"={tenant} FOR UPDATE").SingleAsync();
        var pending = rotate ? gated.PostAsJsonAsync(Keys + "/" + issued!.Key.Id + "/rotate", new RotateApiKeyInput(Expires, 1)) :
            gated.PostAsJsonAsync(Keys, new CreateApiKeyInput("Blocked", [CustomerPermissions.Read], Expires));
        await authorized.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var role = await db.Roles.SingleAsync(r => r.Id == membership.RoleIds[0]);
        role.Update(1, role.Name, role.Permissions.Where(p => p != DirectoryPermissions.ApiKeysManage), new DirectoryActor(tenant, true, Admin));
        await db.SaveChangesAsync(); await tx.CommitAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await pending.WaitAsync(TimeSpan.FromSeconds(10))).StatusCode);
        await using var verify = fixture.DirectoryContext(tenant);
        Assert.Equal(rotate ? 1 : 0, await verify.ApiKeys.CountAsync());
        if (rotate) await Evidence(issued!.Key.Id, 1);
    }

    [Fact]
    public async Task Additive_directory_migration_preserves_existing_memberships_versions_and_timestamps()
    {
        var name = "int01_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(fixture.ConnectionString); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand("CREATE DATABASE \"" + name + "\"", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = name }.ConnectionString;
            var tenant = Guid.NewGuid(); var user = Guid.NewGuid(); var member = Guid.NewGuid();
            var time = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);
            await using var db = new DirectoryDbContext(new DbContextOptionsBuilder<DirectoryDbContext>().UseNpgsql(connection,
                pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "directory")).Options, new FixedTenant(tenant));
            await db.GetService<IMigrator>().MigrateAsync("20261208202506_DirectoryOptimisticConcurrency");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO directory.tenants ("Id","Name","IsActive","Version","CreatedAt","UpdatedAt") VALUES ({tenant},'Existing',true,2,{time},{time});
                INSERT INTO directory.users ("Id","Issuer","Subject","DisplayName","Version","CreatedAt","UpdatedAt") VALUES ({user},'legacy','user','Existing',1,{time},{time});
                INSERT INTO directory.memberships ("Id","TenantId","UserId","IsActive","Version","CreatedAt","UpdatedAt") VALUES ({member},{tenant},{user},true,4,{time},{time});
                """);
            await db.Database.MigrateAsync();
            Assert.Empty(await db.ApiKeys.ToArrayAsync());
            var existing = await db.Memberships.SingleAsync();
            Assert.Equal(member, existing.Id); Assert.Equal(4, existing.Version); Assert.Equal(time, existing.CreatedAt); Assert.Equal(time, existing.UpdatedAt);
            Assert.Equal(2, (await db.Tenants.SingleAsync()).Version);
            await db.GetService<IMigrator>().MigrateAsync("20261208202506_DirectoryOptimisticConcurrency");
            Assert.Equal(1, await db.Memberships.CountAsync());
        }
        finally
        {
            // Only the GUID database created by this test in its disposable PostgreSQL is removed.
            await using var drop = new NpgsqlCommand("DROP DATABASE \"" + name + "\" WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync();
        }
    }

    private async Task Evidence(Guid id, int expected)
    {
        await using var db = fixture.OperationsContext();
        var ids = await db.Audit.Where(a => a.EntityId == id).Select(a => a.Id).ToArrayAsync();
        Assert.Equal(expected, ids.Length);
        Assert.Equal(expected, await db.Outbox.CountAsync(o => ids.Contains(o.EventId)));
    }
    private async Task Authenticated(HttpClient token, string scheme, Func<IMessageBus, IServiceProvider, ClaimsPrincipal, Task> action)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>(); var previous = accessor.HttpContext;
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers.Authorization = token.DefaultRequestHeaders.Authorization!.ToString(); accessor.HttpContext = context;
        try
        {
            var result = await context.AuthenticateAsync(scheme); Assert.True(result.Succeeded); context.User = result.Principal!;
            await action(scope.ServiceProvider.GetRequiredService<IMessageBus>(), scope.ServiceProvider, context.User);
        }
        finally { accessor.HttpContext = previous; }
    }
    private sealed class SignallingAccess(IUserAccessService inner, string subject, TaskCompletionSource authorized) : IUserAccessService
    {
        public async Task<TenantAccess> GetAccessAsync(ClaimsPrincipal principal, Guid tenantId, CancellationToken ct)
        {
            var value = await inner.GetAccessAsync(principal, tenantId, ct);
            if (value.IsActive && ExternalIdentity.From(principal)?.Subject == subject) authorized.TrySetResult();
            return value;
        }
    }
    private sealed record FixedTenant(Guid? TenantId) : ITenantContext;
}
