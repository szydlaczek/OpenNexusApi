using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Platform.Domain;

namespace OpenNexusApi.Tests.Unit;

public sealed class ApiKeyDomainTests
{
    [Fact]
    public void New_permissions_require_explicit_api_key_opt_in()
    {
        var catalog = new OpenNexus.Platform.Core.Security.PermissionCatalog([
            new("directory.admin"), new("customers.read", true), new("future.manage")]);
        Assert.Equal("customers.read", Assert.Single(catalog.ApiKeyPermissions));
        Assert.Equal(3, catalog.All.Count);
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] Eligible = ["customers.read", "customers.update"];
    private static DirectoryActor Actor(Guid tenant, params string[] grants) => new(tenant, false, grants);

    [Fact]
    public void Lifecycle_versions_expiry_rotation_and_terminal_revocation_are_enforced()
    {
        var tenant = Guid.NewGuid(); var actor = Actor(tenant, Eligible);
        var key = New(tenant, actor);
        Assert.Equal(1, key.Version); Assert.Equal(1, key.CredentialVersion);
        key.Update(1, "Changed", ["customers.read"], actor, Eligible);
        Assert.Equal(2, key.Version); Assert.Equal(1, key.CredentialVersion);
        Assert.False(key.IsLive(Now.AddHours(2)));
        key.Rotate(2, new string('b', 64), Now.AddHours(4), Now.AddHours(2), actor);
        Assert.Equal(3, key.Version); Assert.Equal(2, key.CredentialVersion);
        Assert.True(key.IsLive(Now.AddHours(3)));
        key.Revoke(3, Now.AddHours(3), actor);
        Assert.False(key.IsLive(Now.AddHours(3)));
        Assert.Equal(4, key.Version);
        Assert.Throws<DomainException>(() => key.Rotate(4, new string('c', 64), Now.AddDays(1), Now, actor));
        Assert.Throws<DomainException>(() => key.Update(4, "Restored", [], actor, Eligible));
        Assert.Throws<DomainException>(() => key.Revoke(4, Now, actor));
        Assert.Equal(4, key.Version);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    public void Stale_versions_do_not_mutate_any_credential_state(long version)
    {
        var tenant = Guid.NewGuid(); var actor = Actor(tenant, Eligible); var key = New(tenant, actor);
        Assert.Throws<DomainException>(() => key.Update(version, "Stale", [], actor, Eligible));
        Assert.Throws<DomainException>(() => key.Rotate(version, new string('b', 64), Now.AddDays(1), Now, actor));
        Assert.Throws<DomainException>(() => key.Revoke(version, Now, actor));
        Assert.Equal(1, key.Version); Assert.Equal(1, key.CredentialVersion);
        Assert.Null(key.RevokedAt); Assert.Equal(new string('a', 64), key.SecretHash);
        Assert.Equal("Integration", key.Name); Assert.Equal(Now.AddHours(1), key.ExpiresAt);
    }

    [Theory]
    [InlineData("past")]
    [InlineData("too_far")]
    [InlineData("hash")]
    [InlineData("name")]
    [InlineData("duplicate")]
    [InlineData("ineligible")]
    [InlineData("sponsor")]
    public void Invalid_creation_is_rejected_without_http_validation(string problem)
    {
        var tenant = Guid.NewGuid(); var actor = Actor(tenant, Eligible);
        var expiry = problem == "past" ? Now : problem == "too_far" ? Now.AddDays(366) : Now.AddHours(1);
        Assert.Throws<DomainException>(() => ApiKey.Create(tenant, Guid.NewGuid(), problem == "sponsor" ? Guid.Empty : Guid.NewGuid(),
            problem == "name" ? "" : "Integration", problem == "duplicate" ? ["customers.read", "customers.read"] :
                problem == "ineligible" ? ["directory.roles.manage"] : ["customers.read"],
            problem == "hash" ? "plaintext-secret" : new string('a', 64), expiry, Now, actor, Eligible));
    }

    [Fact]
    public void Escalating_stripping_stronger_keys_and_invalid_rotation_leave_state_unchanged()
    {
        var tenant = Guid.NewGuid(); var owner = Actor(tenant, Eligible);
        var key = New(tenant, owner);
        var limited = Actor(tenant);
        Assert.Equal(DomainFailure.AccessDenied, Assert.Throws<DomainException>(() => key.Update(1, "Changed", [], limited, Eligible)).Failure);
        Assert.Throws<DomainException>(() => key.Update(1, "Changed", ["customers.read", "customers.update"], Actor(tenant, "customers.read"), Eligible));
        Assert.Throws<DomainException>(() => key.Rotate(1, new string('b', 64), Now.AddDays(-1), Now, owner));
        Assert.Throws<DomainException>(() => key.Revoke(1, Now, Actor(Guid.NewGuid(), Eligible)));
        Assert.Equal("Integration", key.Name); Assert.Equal(1, key.Version); Assert.Equal(new string('a', 64), key.SecretHash);
    }

    [Fact]
    public void Grant_input_is_copied_and_credentials_have_canonical_shape_and_independent_random_secrets()
    {
        var tenant = Guid.NewGuid(); var grants = new[] { "customers.read" };
        var key = ApiKey.Create(tenant, Guid.NewGuid(), Guid.NewGuid(), "Integration", grants, new string('a', 64), Now.AddHours(1), Now, Actor(tenant, Eligible), Eligible);
        grants[0] = "customers.update";
        Assert.Equal("customers.read", Assert.Single(key.Permissions));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)key.Permissions).Clear());
        var first = ApiKeyCredentials.Generate(key.Id); var second = ApiKeyCredentials.Generate(key.Id);
        Assert.NotEqual(first, second); Assert.Equal(80, first.Length);
        Assert.True(ApiKeyCredentials.TryGetId(first, out var parsed)); Assert.Equal(key.Id, parsed);
        Assert.True(ApiKeyCredentials.Matches(first, ApiKeyCredentials.Hash(first)));
        Assert.False(ApiKeyCredentials.Matches(second, ApiKeyCredentials.Hash(first)));
        Assert.False(ApiKeyCredentials.TryGetId(first + "extra", out _));
    }
    private static ApiKey New(Guid tenant, DirectoryActor actor) =>
        ApiKey.Create(tenant, Guid.NewGuid(), Guid.NewGuid(), "Integration", ["customers.read"], new string('a', 64), Now.AddHours(1), Now, actor, Eligible);
}
