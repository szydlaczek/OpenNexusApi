using System.Text.Json;
using OpenNexus.Modules.Customers.Domain;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Platform.Domain;

namespace OpenNexusApi.Tests.Unit;

public sealed class DomainRulesTests
{
    [Fact]
    public void Identity_equality_uses_both_issuer_and_subject_without_case_normalization()
    {
        Assert.Equal(new UserIdentity("issuer", "subject"), new UserIdentity("issuer", "subject"));
        Assert.NotEqual(new UserIdentity("issuer", "subject"), new UserIdentity("other", "subject"));
        Assert.NotEqual(new UserIdentity("issuer", "subject"), new UserIdentity("issuer", "Subject"));
        Assert.Throws<DomainException>(() => new UserIdentity("", "subject"));
    }

    [Fact]
    public void Owner_role_is_immutable_even_without_application_validation()
    {
        var tenant = Guid.NewGuid();
        var owner = Role.CreateOwner(tenant);
        var actor = new DirectoryActor(tenant, true, ["customers.read"]);
        Assert.Throws<DomainException>(() => owner.Update(1, "Changed", [], actor));
        Assert.Throws<DomainException>(() => owner.EnsureCanDelete(1, actor, false));
        Assert.True(owner.IsOwner);
        Assert.Equal("Owner", owner.Name);
    }

    [Fact]
    public void Role_permissions_are_copied_and_cannot_be_mutated_through_the_read_model()
    {
        var tenant = Guid.NewGuid();
        var input = new[] { "customers.read" };
        var role = Role.Create(tenant, "Reader", input, new DirectoryActor(tenant, false, input));
        input[0] = "customers.delete";
        Assert.Equal("customers.read", Assert.Single(role.Permissions));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)role.Permissions)[0] = "customers.delete");
    }

    [Fact]
    public void Escalating_a_role_fails_without_partially_changing_the_aggregate()
    {
        var tenant = Guid.NewGuid();
        var actor = new DirectoryActor(tenant, false, ["customers.read"]);
        var role = Role.Create(tenant, "Reader", ["customers.read"], actor);
        var failure = Assert.Throws<DomainException>(() => role.Update(1, "Escalated", ["customers.delete"], actor));
        Assert.Equal(DomainFailure.AccessDenied, failure.Failure);
        Assert.Equal("Reader", role.Name);
        Assert.Equal("customers.read", Assert.Single(role.Permissions));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Last_owner_cannot_be_disabled_or_demoted_without_another_owner(bool disable)
    {
        var tenant = Guid.NewGuid();
        var actor = new DirectoryActor(tenant, true, []);
        var role = Role.CreateOwner(tenant);
        var membership = Membership.Create(tenant, UserProfile.Create(new UserIdentity("issuer", "owner"), "Owner"), [role], actor);
        var failure = Assert.Throws<DomainException>(() => membership.ChangeAccess(1, !disable, disable ? [role] : [], actor, false));
        Assert.Equal("last_owner_required", failure.Code);
        Assert.True(membership.IsActive);
        Assert.True(membership.IsOwner);
    }

    [Fact]
    public void Owner_can_be_demoted_when_consistent_facts_confirm_another_owner()
    {
        var tenant = Guid.NewGuid();
        var actor = new DirectoryActor(tenant, true, []);
        var role = Role.CreateOwner(tenant);
        var member = Membership.Create(tenant, UserProfile.Create(new UserIdentity("issuer", "owner"), "Owner"), [role], actor);
        Assert.Throws<NotSupportedException>(() => ((ICollection<MembershipRole>)member.Roles).Clear());
        member.ChangeAccess(1, true, [], actor, hasAnotherActiveOwner: true);
        Assert.True(member.IsActive);
        Assert.False(member.IsOwner);
        Assert.Empty(member.Roles);
    }

    [Fact]
    public void Foreign_roles_and_owner_grants_are_rejected_by_the_domain()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var user = UserProfile.Create(new UserIdentity("issuer", "user"), "User");
        var firstActor = new DirectoryActor(first, true, []);
        var foreignRole = Role.CreateOwner(second);
        Assert.Throws<DomainException>(() => Membership.Create(first, user, [foreignRole], firstActor));
        Assert.Throws<DomainException>(() => Membership.Create(first, user, [Role.CreateOwner(first)], new DirectoryActor(first, false, [])));
    }

    [Fact]
    public void Ordinary_owner_cannot_restore_a_disabled_tenant()
    {
        var tenant = Tenant.Create("Tenant");
        tenant.Update(1, "Disabled", false, provisioningAdministrator: false);
        var failure = Assert.Throws<DomainException>(() => tenant.Update(2, "Restored", true, provisioningAdministrator: false));
        Assert.Equal(DomainFailure.AccessDenied, failure.Failure);
        Assert.False(tenant.IsActive);
        Assert.Equal("Disabled", tenant.Name);
        tenant.Update(2, "Restored", true, provisioningAdministrator: true);
        Assert.True(tenant.IsActive);
    }

    [Fact]
    public void Invalid_profile_update_does_not_change_name_or_identity()
    {
        var profile = UserProfile.Create(new UserIdentity("issuer", "subject"), "Original");
        Assert.Throws<DomainException>(() => profile.UpdateProfile(1, "Changed", "not-an-email"));
        Assert.Equal("Original", profile.DisplayName);
        Assert.Equal(new UserIdentity("issuer", "subject"), profile.Identity);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Won")]
    [InlineData("1")]
    [InlineData("active")]
    public void Customer_status_cannot_be_invalid_without_FluentValidation(string status)
    {
        var failure = Assert.Throws<DomainException>(() => Customer.Create(Guid.NewGuid(), "Acme", status: status));
        Assert.Equal(DomainFailure.InvalidValue, failure.Failure);
    }

    [Fact]
    public void Customer_fields_are_copied_and_invalid_updates_are_atomic()
    {
        var tenant = Guid.NewGuid();
        Customer customer;
        using (var fields = JsonDocument.Parse("{\"nip\":\"123\"}"))
            customer = Customer.Create(tenant, "Acme", customFields: fields.RootElement);
        Assert.Equal("123", customer.CustomFields.GetProperty("nip").GetString());
        Assert.Throws<DomainException>(() => customer.Update(1, "Changed", null, null, "Unknown", null));
        Assert.Equal("Acme", customer.Name);
        Assert.Equal(CustomerStatus.Lead, customer.Status);
        Assert.Equal("123", customer.CustomFields.GetProperty("nip").GetString());
        using var invalidFields = JsonDocument.Parse("[]");
        Assert.Throws<DomainException>(() => customer.Update(1, "Changed", null, null, "Active", invalidFields.RootElement));
        Assert.Equal("Acme", customer.Name);
    }
}
