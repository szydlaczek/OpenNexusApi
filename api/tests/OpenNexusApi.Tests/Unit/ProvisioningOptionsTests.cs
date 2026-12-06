using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using OpenNexus.Modules.Directory.Services;

namespace OpenNexusApi.Tests.Unit;

public sealed class ProvisioningOptionsTests
{
    [Fact]
    public void Configuration_binds_identity_pairs_and_default_options_deny_provisioning()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new("iss", "issuer"), new("sub", "admin")], "test"));
        Assert.False(new ProvisioningOptions().Allows(principal));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Directory:ProvisioningAdministrators:0:Issuer"] = "issuer",
            ["Directory:ProvisioningAdministrators:0:Subject"] = "admin"
        }).Build();
        var options = configuration.GetSection("Directory").Get<ProvisioningOptions>()!;
        Assert.True(options.Allows(principal));
        Assert.False(options.Allows(new ClaimsPrincipal(new ClaimsIdentity(
            [new("iss", "another-issuer"), new("sub", "admin")], "test"))));
    }
}
