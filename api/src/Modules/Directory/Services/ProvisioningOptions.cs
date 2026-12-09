using System.Security.Claims;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Services;

public sealed class ProvisioningOptions
{
    public List<ProvisioningIdentity> ProvisioningAdministrators { get; set; } = [];

    public bool Allows(ClaimsPrincipal principal)
    {
        var identity = ExternalIdentity.From(principal);
        return !ApiKeyPrincipal.IsMachine(principal) && identity is not null && ProvisioningAdministrators.Any(admin =>
            admin.Issuer == identity.Issuer && admin.Subject == identity.Subject);
    }
}

public sealed record ProvisioningIdentity(string Issuer, string Subject);
