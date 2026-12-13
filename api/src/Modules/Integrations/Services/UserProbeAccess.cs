using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Integrations.Services;

public static class UserProbeAccess
{
    public const string Permission = "integrations.probes.execute";

    internal static async Task<bool> AllowedAsync(IMembershipAccessReader? reader, Guid tenantId,
        string? issuer, string? subject, CancellationToken ct)
    {
        if (reader is null || string.IsNullOrWhiteSpace(issuer) || issuer == ApiKeyPrincipal.Issuer ||
            string.IsNullOrWhiteSpace(subject)) return false;

        var current = await reader.ReadAsync(new ExternalIdentity(issuer, subject), tenantId, ct);
        return current.IsActive && current.Permissions.Contains(Permission);
    }
}
