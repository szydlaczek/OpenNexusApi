using System.Security.Claims;

namespace OpenNexus.Platform.Core.Security;

public sealed record ApiKeyIdentity(Guid Id, Guid TenantId, long CredentialVersion);
public interface IApiKeyAuthenticator
{
    Task<ApiKeyIdentity?> AuthenticateAsync(string credential, CancellationToken cancellationToken);
}

public static class ApiKeyPrincipal
{
    public const string AuthenticationType = "OpenNexusApiKey";
    public const string Issuer = "urn:opennexus:api-key";
    private const string Generation = "opennexus:credential-generation";
    public static bool IsMachine(ClaimsPrincipal principal) => principal.Identities.Any(i => i.AuthenticationType == AuthenticationType);
    public static ClaimsPrincipal Create(ApiKeyIdentity key) => new(new ClaimsIdentity(new[]
    {
        new Claim("iss", Issuer), new Claim("sub", key.Id.ToString("N")),
        new Claim(PlatformClaims.TenantId, key.TenantId.ToString()), new Claim(Generation, key.CredentialVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))
    }, AuthenticationType, "sub", "role"));

    public static ApiKeyIdentity? From(ClaimsPrincipal principal)
    {
        if (principal.Identities.Count() != 1 || principal.Identity?.AuthenticationType != AuthenticationType ||
            principal.Identity.IsAuthenticated != true || ExternalIdentity.From(principal) is not { Issuer: Issuer } identity) return null;
        var tenants = principal.FindAll(PlatformClaims.TenantId).ToArray();
        var generations = principal.FindAll(Generation).ToArray();
        return tenants.Length == 1 && generations.Length == 1 && Guid.TryParseExact(identity.Subject, "N", out var id) && id != Guid.Empty &&
            Guid.TryParse(tenants[0].Value, out var tenant) && tenant != Guid.Empty && long.TryParse(generations[0].Value, out var version) && version > 0
            ? new(id, tenant, version) : null;
    }
}
