using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Security;
using OpenNexusApi.Tests.Infrastructure;

namespace OpenNexusApi.Tests.Integration;

public sealed class DirectoryAccessTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Provisioning_requires_configured_identity_and_creates_owner_atomically()
    {
        using var anonymous = fixture.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/tenants", new CreateTenantInput("Forbidden"))).StatusCode);
        using var outsider = fixture.IdentityClient("not-configured");
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.PostAsJsonAsync("/api/tenants", new CreateTenantInput("Forbidden"))).StatusCode);
        using var forgedIssuer = fixture.IdentityClient(ApiFixture.ProvisioningSubject, issuer: ApiFixture.OtherIssuer);
        Assert.Equal(HttpStatusCode.Forbidden, (await forgedIssuer.PostAsJsonAsync("/api/tenants", new CreateTenantInput("Forbidden"))).StatusCode);

        var id = await CreateTenantAsync();
        using var owner = Owner(id);
        var me = (await owner.GetFromJsonAsync<MeResponse>("/api/me"))!;
        Assert.True(me.IsOwner);
        Assert.True(me.HasActiveMembership);
        Assert.Contains(CustomerPermissions.Create, me.Permissions);
        Assert.Contains(DirectoryPermissions.MembersManage, me.Permissions);
        await using var db = fixture.DirectoryContext(id);
        Assert.Equal(1, await db.Memberships.CountAsync());
        Assert.Equal(1, await db.Roles.CountAsync(role => role.IsOwner));
        Assert.Equal(1, await db.MembershipRoles.CountAsync());
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/customers", new CustomerInput("Acme"))).StatusCode);
        using var bootstrap = Owner(null);
        Assert.Equal(HttpStatusCode.Conflict, (await bootstrap.PostAsJsonAsync("/api/tenants", new CreateTenantInput("Duplicate", id))).StatusCode);
        Assert.Equal(1, await db.Memberships.CountAsync());
    }

    [Fact]
    public async Task Claims_alone_do_not_grant_business_or_module_access()
    {
        var tenant = await CreateTenantAsync();
        using var outsider = fixture.IdentityClient(Guid.NewGuid().ToString(), tenant,
            additionalClaims: [new("permission", CustomerPermissions.Read), new("role", "Owner")]);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync("/api/modules")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync("/api/roles")).StatusCode);
        var me = (await outsider.GetFromJsonAsync<MeResponse>("/api/me"))!;
        Assert.False(me.HasActiveMembership);
        Assert.Empty(me.Permissions);
    }

    [Fact]
    public async Task Database_role_changes_take_effect_with_the_same_token()
    {
        var tenant = await CreateTenantAsync();
        using var owner = Owner(tenant);
        var role = await CreateRoleAsync(owner, [CustomerPermissions.Read]);
        var subject = Guid.NewGuid().ToString();
        await AddMemberAsync(owner, subject, [role.Id]);
        using var reader = fixture.IdentityClient(subject, tenant,
            additionalClaims: [new Claim("permission", CustomerPermissions.Delete)]);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync("/api/customers", new CustomerInput("No create"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"/api/customers/{Guid.NewGuid()}")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/roles/{role.Id}", new UpdateRoleInput(role.Name, [], ExpectedVersion: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/roles/{role.Id}", new UpdateRoleInput(role.Name,
            [CustomerPermissions.Read, CustomerPermissions.Create], ExpectedVersion: 2))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await reader.PostAsJsonAsync("/api/customers", new CustomerInput("Allowed"))).StatusCode);
    }

    [Fact]
    public async Task Revoked_membership_blocks_the_existing_token_and_can_be_restored()
    {
        var tenant = await CreateTenantAsync();
        using var owner = Owner(tenant);
        var role = await CreateRoleAsync(owner, [CustomerPermissions.Read]);
        var subject = Guid.NewGuid().ToString();
        var member = await AddMemberAsync(owner, subject, [role.Id]);
        using var reader = fixture.IdentityClient(subject, tenant);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/memberships/{member.Id}",
            new UpdateMembershipInput(false, [role.Id], ExpectedVersion: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/modules")).StatusCode);
        Assert.Empty((await reader.GetFromJsonAsync<PagedResult<TenantResponse>>("/api/tenants"))!.Items);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/memberships/{member.Id}",
            new UpdateMembershipInput(true, [role.Id], ExpectedVersion: 2))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task Disabled_tenant_blocks_business_access_and_provisioning_admin_can_restore_it()
    {
        var tenant = await CreateTenantAsync();
        using var owner = Owner(tenant);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/tenants/{tenant}", new UpdateTenantInput("Disabled", false, ExpectedVersion: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/modules")).StatusCode);
        Assert.False((await owner.GetFromJsonAsync<MeResponse>("/api/me"))!.HasActiveMembership);
        Assert.DoesNotContain((await owner.GetFromJsonAsync<PagedResult<TenantResponse>>("/api/tenants"))!.Items,
            item => item.Id == tenant);
        using var bootstrap = Owner(null);
        Assert.Equal(HttpStatusCode.OK, (await bootstrap.PutAsJsonAsync($"/api/tenants/{tenant}", new UpdateTenantInput("Restored", true, ExpectedVersion: 2))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task Ordinary_owner_can_disable_own_tenant_but_cannot_restore_it_or_provision_another()
    {
        var tenant = await CreateTenantAsync();
        using var bootstrap = Owner(tenant);
        var ownerRole = (await bootstrap.GetFromJsonAsync<PagedResult<RoleResponse>>("/api/roles"))!.Items.Single(role => role.IsOwner);
        var subject = Guid.NewGuid().ToString();
        await AddMemberAsync(bootstrap, subject, [ownerRole.Id]);
        using var ordinaryOwner = fixture.IdentityClient(subject, tenant);
        Assert.Equal(HttpStatusCode.Forbidden, (await ordinaryOwner.PostAsJsonAsync("/api/tenants", new CreateTenantInput("Another"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ordinaryOwner.PutAsJsonAsync($"/api/tenants/{tenant}", new UpdateTenantInput("Disabled", false, ExpectedVersion: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ordinaryOwner.PutAsJsonAsync($"/api/tenants/{tenant}", new UpdateTenantInput("Denied restore", true, ExpectedVersion: 2))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bootstrap.PutAsJsonAsync($"/api/tenants/{tenant}", new UpdateTenantInput("Restored", true, ExpectedVersion: 2))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ordinaryOwner.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task Inflight_owner_update_cannot_restore_a_tenant_disabled_while_waiting_for_its_lock()
    {
        var tenantId = await CreateTenantAsync();
        using var bootstrap = Owner(tenantId);
        var ownerRole = (await bootstrap.GetFromJsonAsync<PagedResult<RoleResponse>>("/api/roles"))!.Items.Single(role => role.IsOwner);
        var subject = Guid.NewGuid().ToString();
        await AddMemberAsync(bootstrap, subject, [ownerRole.Id]);
        var authorized = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var gatedFactory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var original = services.Single(descriptor => descriptor.ServiceType == typeof(IUserAccessService));
            services.Remove(original);
            services.AddScoped<IUserAccessService>(provider => new SignallingAccessService(
                (IUserAccessService)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!), subject, authorized));
        }));
        using var token = fixture.IdentityClient(subject, tenantId);
        using var owner = gatedFactory.CreateClient();
        owner.DefaultRequestHeaders.Authorization = token.DefaultRequestHeaders.Authorization;
        await using var db = fixture.DirectoryContext(tenantId);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var tenant = await db.Tenants.FromSqlInterpolated($"SELECT * FROM directory.tenants WHERE \"Id\" = {tenantId} FOR UPDATE").SingleAsync();
        var pendingUpdate = owner.PutAsJsonAsync($"/api/tenants/{tenantId}", new UpdateTenantInput("Must stay disabled", true, ExpectedVersion: 1));
        await authorized.Task.WaitAsync(TimeSpan.FromSeconds(10));
        tenant.Update(1, tenant.Name, false, provisioningAdministrator: true);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await pendingUpdate.WaitAsync(TimeSpan.FromSeconds(10))).StatusCode);
        await db.Entry(tenant).ReloadAsync();
        Assert.False(tenant.IsActive);
    }

    [Fact]
    public async Task Profiles_and_tenant_lists_are_scoped_by_issuer_and_subject()
    {
        var first = await CreateTenantAsync();
        var second = await CreateTenantAsync();
        var subject = Guid.NewGuid().ToString();
        using var firstOwner = Owner(first);
        using var secondOwner = Owner(second);
        await AddMemberAsync(firstOwner, subject, []);
        await AddMemberAsync(secondOwner, subject, []);
        using var user = fixture.IdentityClient(subject);
        var ownTenants = (await user.GetFromJsonAsync<PagedResult<TenantResponse>>("/api/tenants"))!;
        Assert.Equal(2, ownTenants.TotalCount);
        Assert.Contains(ownTenants.Items, item => item.Id == first);
        Assert.Contains(ownTenants.Items, item => item.Id == second);
        var profile = await user.PutAsJsonAsync("/api/me", new ProfileInput("Own profile", "own@example.com", ExpectedVersion: 1));
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        Assert.Equal("Own profile", (await user.GetFromJsonAsync<MeResponse>("/api/me"))!.Profile.DisplayName);

        using var otherIssuer = fixture.IdentityClient(subject, first, ApiFixture.OtherIssuer);
        Assert.Empty((await otherIssuer.GetFromJsonAsync<PagedResult<TenantResponse>>("/api/tenants"))!.Items);
        Assert.Equal(HttpStatusCode.Forbidden, (await otherIssuer.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await otherIssuer.PutAsJsonAsync("/api/me", new ProfileInput("Other identity", ExpectedVersion: 0))).StatusCode);
        Assert.Equal("Other identity", (await otherIssuer.GetFromJsonAsync<MeResponse>("/api/me"))!.Profile.DisplayName);
        Assert.Equal("Own profile", (await user.GetFromJsonAsync<MeResponse>("/api/me"))!.Profile.DisplayName);
    }

    [Fact]
    public async Task Unknown_identity_can_manage_own_profile_without_a_tenant_but_cannot_access_business_data()
    {
        using var user = fixture.IdentityClient(Guid.NewGuid().ToString());
        var before = (await user.GetFromJsonAsync<MeResponse>("/api/me"))!;
        Assert.Null(before.Profile.Id);
        Assert.Null(before.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await user.PutAsJsonAsync("/api/me", new ProfileInput("New profile", ExpectedVersion: 0))).StatusCode);
        Assert.NotNull((await user.GetFromJsonAsync<MeResponse>("/api/me"))!.Profile.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task Directory_records_cannot_be_read_changed_or_assigned_across_tenants()
    {
        var first = await CreateTenantAsync();
        var second = await CreateTenantAsync();
        using var firstOwner = Owner(first);
        using var secondOwner = Owner(second);
        var firstRole = await CreateRoleAsync(firstOwner, [CustomerPermissions.Read]);
        var firstMember = await AddMemberAsync(firstOwner, Guid.NewGuid().ToString(), [firstRole.Id]);
        Assert.DoesNotContain((await secondOwner.GetFromJsonAsync<PagedResult<RoleResponse>>("/api/roles"))!.Items,
            role => role.Id == firstRole.Id);
        Assert.DoesNotContain((await secondOwner.GetFromJsonAsync<PagedResult<MembershipResponse>>("/api/memberships"))!.Items,
            member => member.Id == firstMember.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await secondOwner.GetAsync($"/api/roles/{firstRole.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await secondOwner.GetAsync($"/api/memberships/{firstMember.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await secondOwner.PutAsJsonAsync($"/api/roles/{firstRole.Id}", new UpdateRoleInput("Hijacked", [], ExpectedVersion: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await secondOwner.DeleteAsync($"/api/roles/{firstRole.Id}?expectedVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await secondOwner.PutAsJsonAsync($"/api/memberships/{firstMember.Id}", new UpdateMembershipInput(false, [], ExpectedVersion: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await secondOwner.PostAsJsonAsync("/api/memberships",
            new CreateMembershipInput(ApiFixture.Issuer, Guid.NewGuid().ToString(), "Cross tenant", [firstRole.Id]))).StatusCode);
        using var ordinaryFirstMember = fixture.IdentityClient(firstMember.Subject, first);
        Assert.Equal(HttpStatusCode.NotFound, (await ordinaryFirstMember.GetAsync($"/api/tenants/{second}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ordinaryFirstMember.PutAsJsonAsync($"/api/tenants/{second}",
            new UpdateTenantInput("Hijacked", false, ExpectedVersion: 1))).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Last_active_owner_cannot_be_demoted_or_disabled(bool disable)
    {
        var tenant = await CreateTenantAsync();
        using var owner = Owner(tenant);
        var membership = (await owner.GetFromJsonAsync<PagedResult<MembershipResponse>>("/api/memberships"))!.Items.Single();
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync($"/api/memberships/{membership.Id}",
            new UpdateMembershipInput(!disable, disable ? membership.RoleIds : [], ExpectedVersion: 1))).StatusCode);
        Assert.True((await owner.GetFromJsonAsync<MeResponse>("/api/me"))!.IsOwner);
    }

    [Fact]
    public async Task Concurrent_owner_demotions_leave_an_active_owner()
    {
        var tenant = await CreateTenantAsync();
        using var owner = Owner(tenant);
        var ownMembership = (await owner.GetFromJsonAsync<PagedResult<MembershipResponse>>("/api/memberships"))!.Items.Single();
        var otherSubject = Guid.NewGuid().ToString();
        var other = await AddMemberAsync(owner, otherSubject, ownMembership.RoleIds);
        using var otherOwner = fixture.IdentityClient(otherSubject, tenant);
        var results = await Task.WhenAll(
            owner.PutAsJsonAsync($"/api/memberships/{ownMembership.Id}", new UpdateMembershipInput(true, [], ExpectedVersion: 1)),
            otherOwner.PutAsJsonAsync($"/api/memberships/{other.Id}", new UpdateMembershipInput(true, [], ExpectedVersion: 1)));
        Assert.Equal(1, results.Count(result => result.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, results.Count(result => result.StatusCode == HttpStatusCode.Conflict));
        await using var db = fixture.DirectoryContext(tenant);
        Assert.Equal(1, await db.Memberships.CountAsync(member => member.IsActive && member.Roles.Any(role => role.Role.IsOwner)));
    }

    [Fact]
    public async Task System_role_and_assigned_roles_are_protected_and_unused_roles_can_be_deleted()
    {
        var tenant = await CreateTenantAsync();
        using var owner = Owner(tenant);
        var ownerRole = (await owner.GetFromJsonAsync<PagedResult<RoleResponse>>("/api/roles"))!.Items.Single();
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync($"/api/roles/{ownerRole.Id}", new UpdateRoleInput("Changed", [], ExpectedVersion: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync($"/api/roles/{ownerRole.Id}?expectedVersion=1")).StatusCode);
        var role = await CreateRoleAsync(owner, []);
        var member = await AddMemberAsync(owner, Guid.NewGuid().ToString(), [role.Id]);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync($"/api/roles/{role.Id}?expectedVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/memberships/{member.Id}", new UpdateMembershipInput(true, [], ExpectedVersion: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/roles/{role.Id}?expectedVersion=1")).StatusCode);
    }

    [Fact]
    public async Task Limited_managers_cannot_grant_higher_privileges_or_touch_more_privileged_roles()
    {
        var tenant = await CreateTenantAsync();
        using var owner = Owner(tenant);
        var limitedRole = await CreateRoleAsync(owner,
            [DirectoryPermissions.RolesManage, DirectoryPermissions.RolesRead, DirectoryPermissions.MembersManage, CustomerPermissions.Read]);
        var subject = Guid.NewGuid().ToString();
        await AddMemberAsync(owner, subject, [limitedRole.Id]);
        using var manager = fixture.IdentityClient(subject, tenant);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync("/api/roles",
            new RoleInput("Escalated", [CustomerPermissions.Delete]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PutAsJsonAsync($"/api/roles/{limitedRole.Id}",
            new UpdateRoleInput(limitedRole.Name, [CustomerPermissions.Delete], ExpectedVersion: 1))).StatusCode);
        var powerfulRole = await CreateRoleAsync(owner, [CustomerPermissions.Delete]);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PutAsJsonAsync($"/api/roles/{powerfulRole.Id}", new UpdateRoleInput("Stripped", [], ExpectedVersion: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.DeleteAsync($"/api/roles/{powerfulRole.Id}?expectedVersion=1")).StatusCode);
        var ownerRole = (await owner.GetFromJsonAsync<PagedResult<RoleResponse>>("/api/roles"))!.Items.Single(role => role.IsOwner);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync("/api/memberships",
            new CreateMembershipInput(ApiFixture.Issuer, Guid.NewGuid().ToString(), "Escalation", [ownerRole.Id]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync("/api/memberships",
            new CreateMembershipInput(ApiFixture.Issuer, Guid.NewGuid().ToString(), "Escalation", [powerfulRole.Id]))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await manager.PostAsJsonAsync("/api/roles", new RoleInput("Allowed", [CustomerPermissions.Read]))).StatusCode);
    }

    [Fact]
    public async Task Validation_pagination_and_duplicate_identity_memberships_have_explicit_errors()
    {
        var tenant = await CreateTenantAsync();
        using var owner = Owner(tenant);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/roles", new RoleInput("Unknown", ["unknown.permission"]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/roles", new RoleInput("Owner", []))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/roles", new { name = "Null", permissions = (string[]?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/memberships",
            new CreateMembershipInput("", "", "", [Guid.Empty]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync("/api/me", new ProfileInput(" ", "invalid", ExpectedVersion: 1))).StatusCode);
        foreach (var route in new[] { "/api/roles", "/api/memberships", "/api/tenants" })
            Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync(route + "?pageSize=101")).StatusCode);
        var subject = Guid.NewGuid().ToString();
        await AddMemberAsync(owner, subject, []);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/memberships",
            new CreateMembershipInput(ApiFixture.Issuer, subject, "Duplicate", []))).StatusCode);
        var permissions = (await owner.GetFromJsonAsync<string[]>("/api/permissions"))!;
        Assert.Contains(CustomerPermissions.Read, permissions);
        Assert.Contains(DirectoryPermissions.MembersManage, permissions);
    }

    [Fact]
    public async Task Missing_or_ambiguous_subject_is_rejected_even_for_profile_routes()
    {
        using var missing = fixture.TokenClient([]);
        using var ambiguous = fixture.TokenClient([new("sub", "first"), new("sub", "second")]);
        Assert.Equal(HttpStatusCode.Forbidden, (await missing.GetAsync("/api/me")).StatusCode);
        // A non-string/ambiguous standard sub claim is rejected by JWT validation itself.
        Assert.Equal(HttpStatusCode.Unauthorized, (await ambiguous.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Database_foreign_keys_reject_cross_tenant_assignments()
    {
        var first = await CreateTenantAsync();
        var second = await CreateTenantAsync();
        await using var firstDb = fixture.DirectoryContext(first);
        var foreignRole = await firstDb.Roles.SingleAsync();
        await using var secondDb = fixture.DirectoryContext(second);
        var ownAssignment = await secondDb.MembershipRoles.SingleAsync();
        // Simulate persistence bypassing the aggregate, to test the database's independent protection.
        secondDb.Entry(ownAssignment).Property(assignment => assignment.RoleId).CurrentValue = foreignRole.Id;
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => secondDb.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(exception.InnerException).SqlState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Detached_spoofed_directory_role_cannot_change_a_foreign_row(bool delete)
    {
        var first = await CreateTenantAsync();
        var second = await CreateTenantAsync();
        using var owner = Owner(first);
        var role = await CreateRoleAsync(owner, []);
        await using var attacker = fixture.DirectoryContext(second);
        var spoof = Role.Create(second, "Hijacked", [], new DirectoryActor(second, false, []));
        attacker.Entry(spoof).Property(entity => entity.Id).CurrentValue = role.Id;
        if (delete) attacker.Remove(spoof); else attacker.Update(spoof);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => attacker.SaveChangesAsync());
    }

    private HttpClient Owner(Guid? tenantId) => fixture.IdentityClient(ApiFixture.ProvisioningSubject, tenantId);

    private sealed class SignallingAccessService(IUserAccessService inner, string subject, TaskCompletionSource authorized) : IUserAccessService
    {
        public async Task<TenantAccess> GetAccessAsync(ClaimsPrincipal principal, Guid tenantId, CancellationToken cancellationToken)
        {
            var access = await inner.GetAccessAsync(principal, tenantId, cancellationToken);
            if (access.IsActive && ExternalIdentity.From(principal)?.Subject == subject) authorized.TrySetResult();
            return access;
        }
    }

    private async Task<Guid> CreateTenantAsync()
    {
        using var bootstrap = Owner(null);
        var response = await bootstrap.PostAsJsonAsync("/api/tenants", new CreateTenantInput("Tenant " + Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bootstrap.GetAsync(response.Headers.Location)).StatusCode);
        return (await response.Content.ReadFromJsonAsync<TenantResponse>())!.Id;
    }

    private static async Task<RoleResponse> CreateRoleAsync(HttpClient owner, string[] permissions)
    {
        var response = await owner.PostAsJsonAsync("/api/roles", new RoleInput("Role " + Guid.NewGuid(), permissions));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync(response.Headers.Location)).StatusCode);
        return (await response.Content.ReadFromJsonAsync<RoleResponse>())!;
    }

    private static async Task<MembershipResponse> AddMemberAsync(HttpClient owner, string subject, Guid[] roleIds)
    {
        var response = await owner.PostAsJsonAsync("/api/memberships", new CreateMembershipInput(ApiFixture.Issuer, subject, "User " + subject, roleIds));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync(response.Headers.Location)).StatusCode);
        return (await response.Content.ReadFromJsonAsync<MembershipResponse>())!;
    }
}
