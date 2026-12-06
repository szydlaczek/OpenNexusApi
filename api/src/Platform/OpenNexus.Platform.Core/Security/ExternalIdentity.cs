using System.Security.Claims;

namespace OpenNexus.Platform.Core.Security;

public sealed record ExternalIdentity(string Issuer, string Subject)
{
    public static ExternalIdentity? From(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true) return null;
        var issuers = principal.FindAll("iss").ToArray();
        var subjects = principal.FindAll("sub").ToArray();
        return issuers.Length == 1 && subjects.Length == 1 &&
               !string.IsNullOrWhiteSpace(issuers[0].Value) && issuers[0].Value.Length <= 512 &&
               !string.IsNullOrWhiteSpace(subjects[0].Value) && subjects[0].Value.Length <= 256
            ? new ExternalIdentity(issuers[0].Value, subjects[0].Value)
            : null;
    }
}
