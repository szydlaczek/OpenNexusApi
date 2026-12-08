using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Platform.Domain;

namespace OpenNexusApi.Tests.Unit;

public sealed class DirectoryVersionTests
{
    [Fact]
    public void Successful_edits_increment_each_root_once_including_role_only_membership_changes()
    {
        var tenant = Tenant.Create("Original");
        var actor = new DirectoryActor(tenant.Id, true, []);
        var user = UserProfile.Create(new UserIdentity("issuer", "subject"), "Original", "user@example.com");
        var role = Role.Create(tenant.Id, "Original", [], actor);
        var member = Membership.Create(tenant.Id, user, [], actor);
        Assert.Equal(1, tenant.Version);
        Assert.Equal(1, user.Version);
        Assert.Equal(1, role.Version);
        Assert.Equal(1, member.Version);
        Assert.Equal("user@example.com", user.Email);

        tenant.Update(1, "Changed", true, false);
        user.UpdateProfile(1, "Changed", "changed@example.com");
        role.Update(1, "Changed", [], actor);
        member.ChangeAccess(1, true, [role], actor, false);
        Assert.Equal(2, tenant.Version);
        Assert.Equal(2, user.Version);
        Assert.Equal(2, role.Version);
        Assert.Equal(2, member.Version);
        Assert.True(member.IsActive);
        Assert.Equal(role.Id, Assert.Single(member.Roles).RoleId);
        role.EnsureCanDelete(2, actor, false);
        Assert.Equal(2, role.Version);
        Assert.Throws<DomainException>(() => role.EnsureCanDelete(1, actor, false));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    public void Invalid_or_stale_versions_do_not_mutate_any_root(long expected)
    {
        var tenant = Tenant.Create("Original");
        var actor = new DirectoryActor(tenant.Id, true, []);
        var user = UserProfile.Create(new UserIdentity("issuer", "subject"), "Original", "user@example.com");
        var role = Role.Create(tenant.Id, "Original", [], actor);
        var member = Membership.Create(tenant.Id, user, [role], actor);
        var actions = new Action[]
        {
            () => tenant.Update(expected, "Changed", false, false),
            () => user.UpdateProfile(expected, "Changed", null),
            () => role.Update(expected, "Changed", [], actor),
            () => member.ChangeAccess(expected, false, [], actor, false),
            () => role.EnsureCanDelete(expected, actor, false)
        };
        foreach (var action in actions)
            Assert.Equal("directory_version_conflict", Assert.Throws<DomainException>(action).Code);
        Assert.Equal(1, tenant.Version);
        Assert.Equal("Original", tenant.Name);
        Assert.True(tenant.IsActive);
        Assert.Equal(1, user.Version);
        Assert.Equal("Original", user.DisplayName);
        Assert.Equal("user@example.com", user.Email);
        Assert.Equal(1, role.Version);
        Assert.Equal("Original", role.Name);
        Assert.Equal(1, member.Version);
        Assert.True(member.IsActive);
        Assert.Equal(role.Id, Assert.Single(member.Roles).RoleId);
    }

    [Fact]
    public void Validation_and_access_failures_do_not_consume_a_version_or_partially_change_state()
    {
        var tenant = Tenant.Create("Original");
        var actor = new DirectoryActor(tenant.Id, true, []);
        var user = UserProfile.Create(new UserIdentity("issuer", "subject"), "Original");
        var role = Role.Create(tenant.Id, "Original", [], actor);
        var owner = Role.CreateOwner(tenant.Id);
        var member = Membership.Create(tenant.Id, user, [owner], actor);
        Assert.Throws<DomainException>(() => tenant.Update(1, "", false, false));
        Assert.Throws<DomainException>(() => user.UpdateProfile(1, "Changed", "invalid"));
        Assert.Throws<DomainException>(() => role.Update(1, "Owner", [], actor));
        Assert.Throws<DomainException>(() => member.ChangeAccess(1, false, [], actor, false));
        Assert.Throws<DomainException>(() => owner.Update(1, "Changed", [], actor));
        Assert.Equal(1, tenant.Version);
        Assert.Equal("Original", tenant.Name);
        Assert.True(tenant.IsActive);
        Assert.Equal(1, user.Version);
        Assert.Equal("Original", user.DisplayName);
        Assert.Null(user.Email);
        Assert.Equal(1, role.Version);
        Assert.Equal("Original", role.Name);
        Assert.Equal(1, member.Version);
        Assert.True(member.IsOwner);
        Assert.True(member.IsActive);
        Assert.Equal(1, owner.Version);
    }
}
