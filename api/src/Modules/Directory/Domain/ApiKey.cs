using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Directory.Domain;

public sealed class ApiKey : TenantEntity, IAggregateRoot
{
    private string[] _permissions = [];
    public string Name { get; private set; } = "";
    public string SecretHash { get; private set; } = "";
    public Guid SponsorMembershipId { get; private set; }
    public IReadOnlyList<string> Permissions => Array.AsReadOnly(_permissions);
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public long Version { get; private set; } = 1;
    public long CredentialVersion { get; private set; } = 1;
    private ApiKey() { }
    private ApiKey(Guid tenantId, Guid id) : base(tenantId, id) { }

    public static ApiKey Create(Guid tenantId, Guid id, Guid sponsorMembershipId, string name, IEnumerable<string> permissions,
        string secretHash, DateTimeOffset expiresAt, DateTimeOffset now, DirectoryActor actor, IReadOnlyCollection<string> eligible)
    {
        actor.EnsureTenant(tenantId);
        var values = Grants(permissions, actor, eligible);
        var title = DomainRules.Text(name, 200, "api_key_name");
        var sponsor = DomainRules.Identifier(sponsorMembershipId, "sponsor_membership");
        ValidateHash(secretHash); ValidateExpiry(expiresAt, now);
        return new ApiKey(tenantId, id) { Name = title, SponsorMembershipId = sponsor, _permissions = values,
            SecretHash = secretHash, ExpiresAt = expiresAt.ToUniversalTime() };
    }
    public void Update(long expectedVersion, string name, IEnumerable<string> permissions, DirectoryActor actor, IReadOnlyCollection<string> eligible)
    {
        Authorize(actor); EnsureEditable(expectedVersion);
        var values = Grants(permissions, actor, eligible);
        var title = DomainRules.Text(name, 200, "api_key_name");
        Name = title; _permissions = values; Version++;
    }
    public void Rotate(long expectedVersion, string secretHash, DateTimeOffset expiresAt, DateTimeOffset now, DirectoryActor actor)
    {
        Authorize(actor); EnsureEditable(expectedVersion);
        ValidateHash(secretHash); ValidateExpiry(expiresAt, now);
        if (CredentialVersion == long.MaxValue || secretHash == SecretHash)
            throw new DomainException("api_key_rotation_conflict", "Generate a new credential before rotating.");
        SecretHash = secretHash; ExpiresAt = expiresAt.ToUniversalTime(); CredentialVersion++; Version++;
    }
    public void Revoke(long expectedVersion, DateTimeOffset now, DirectoryActor actor)
    {
        Authorize(actor); EnsureEditable(expectedVersion);
        RevokedAt = now.ToUniversalTime(); Version++;
    }
    public bool IsLive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;
    private void Authorize(DirectoryActor actor) { actor.EnsureTenant(TenantId); actor.EnsureCanGrant(_permissions); }
    private void EnsureEditable(long expectedVersion)
    {
        DirectoryVersion.Ensure(Version, expectedVersion);
        if (RevokedAt is not null) throw new DomainException("api_key_revoked", "Revoked keys cannot be changed or restored.");
    }
    private static string[] Grants(IEnumerable<string> permissions, DirectoryActor actor, IReadOnlyCollection<string> eligible)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        var values = permissions.ToArray();
        if (values.Length > 1000 || values.Any(p => string.IsNullOrWhiteSpace(p) || !eligible.Contains(p)) ||
            values.Distinct(StringComparer.Ordinal).Count() != values.Length)
            throw new DomainException("invalid_api_key_grants", "Use distinct API-key eligible permissions, at most 1000.", DomainFailure.InvalidValue);
        actor.EnsureCanGrant(values);
        return values.Order(StringComparer.Ordinal).ToArray();
    }
    private static void ValidateExpiry(DateTimeOffset expiresAt, DateTimeOffset now)
    {
        if (expiresAt <= now || expiresAt > now.AddDays(365))
            throw new DomainException("invalid_api_key_expiry", "Expiry must be in the future, at most 365 days from now.", DomainFailure.InvalidValue);
    }
    private static void ValidateHash(string hash)
    {
        if (hash is not { Length: 64 } || hash.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new DomainException("invalid_api_key_hash", "A SHA-256 credential digest is required.", DomainFailure.InvalidValue);
    }
}
