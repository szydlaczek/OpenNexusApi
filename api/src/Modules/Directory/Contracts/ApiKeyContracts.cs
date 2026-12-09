using OpenNexus.Modules.Directory.Domain;

namespace OpenNexus.Modules.Directory.Contracts;

public sealed record CreateApiKeyInput(string Name, string[] Permissions, DateTimeOffset ExpiresAt);
public sealed record UpdateApiKeyInput(string Name, string[] Permissions, long? ExpectedVersion = null);
public sealed record RotateApiKeyInput(DateTimeOffset ExpiresAt, long? ExpectedVersion = null);
public sealed record RevokeApiKeyInput(long? ExpectedVersion = null);
public sealed record ApiKeyResponse(Guid Id, string Name, string[] Permissions, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt,
    long Version, long CredentialVersion, Guid SponsorMembershipId, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static ApiKeyResponse From(ApiKey key) => new(key.Id, key.Name, key.Permissions.ToArray(), key.ExpiresAt, key.RevokedAt,
        key.Version, key.CredentialVersion, key.SponsorMembershipId, key.CreatedAt, key.UpdatedAt);
}
public sealed record IssuedApiKeyResponse(ApiKeyResponse Key, string Credential)
{
    public override string ToString() => $"IssuedApiKeyResponse {{ Id = {Key.Id}, Credential = [redacted] }}";
}
