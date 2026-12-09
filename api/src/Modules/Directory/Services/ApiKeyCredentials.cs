using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Services;

public static class ApiKeyCredentials
{
    public static string Generate(Guid id) => "onx_" + id.ToString("N") + "." + WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    public static string Hash(string credential) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(credential)));
    public static bool TryGetId(string credential, out Guid id)
    {
        id = Guid.Empty;
        return credential is { Length: 80 } && credential.StartsWith("onx_", StringComparison.Ordinal) && credential[36] == '.' &&
            Guid.TryParseExact(credential.AsSpan(4, 32), "N", out id) && id != Guid.Empty &&
            credential.AsSpan(37).ToArray().All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    }
    public static bool Matches(string credential, string hash) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(credential)), Convert.FromHexString(hash));
}

internal sealed class DirectoryApiKeyAuthenticator(DirectoryDbContext db, IUserAccessService access) : IApiKeyAuthenticator
{
    public async Task<ApiKeyIdentity?> AuthenticateAsync(string credential, CancellationToken cancellationToken)
    {
        if (!ApiKeyCredentials.TryGetId(credential, out var id)) return null;
        // Pre-authentication lookup only: the tenant is trusted solely after the digest is verified.
        var key = await db.ApiKeys.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(k => k.Id == id, cancellationToken);
        if (key is null || !ApiKeyCredentials.Matches(credential, key.SecretHash)) return null;
        var identity = new ApiKeyIdentity(key.Id, key.TenantId, key.CredentialVersion);
        var current = await access.GetAccessAsync(ApiKeyPrincipal.Create(identity), key.TenantId, cancellationToken);
        return current.IsActive ? identity : null;
    }
}
