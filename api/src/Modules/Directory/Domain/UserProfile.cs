using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Directory.Domain;

public sealed class UserProfile : Entity, IAggregateRoot
{
    public string Issuer { get; private set; } = string.Empty;
    public string Subject { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public string? Email { get; private set; }
    public UserIdentity Identity => new(Issuer, Subject);
    public long Version { get; private set; } = 1;
    private UserProfile() { }

    public static UserProfile Create(UserIdentity identity, string displayName, string? email = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var profile = new UserProfile { Issuer = identity.Issuer, Subject = identity.Subject };
        profile.Configure(displayName, email);
        return profile;
    }

    public void UpdateProfile(long expectedVersion, string displayName, string? email)
    {
        DirectoryVersion.Ensure(Version, expectedVersion);
        Configure(displayName, email);
        Version++;
    }

    private void Configure(string displayName, string? email)
    {
        var name = DomainRules.Text(displayName, 200, "display_name");
        if (email is { Length: > 320 } || !string.IsNullOrEmpty(email) && !email.Contains('@'))
            throw new DomainException("invalid_email", "Email is invalid.", DomainFailure.InvalidValue);
        DisplayName = name;
        Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
    }
}
