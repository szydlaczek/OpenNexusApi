using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Directory.Domain;

public sealed class UserProfile : Entity, IAggregateRoot
{
    public string Issuer { get; private set; } = string.Empty;
    public string Subject { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public string? Email { get; private set; }
    public UserIdentity Identity => new(Issuer, Subject);
    private UserProfile() { }

    public static UserProfile Create(UserIdentity identity, string displayName)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return new UserProfile { Issuer = identity.Issuer, Subject = identity.Subject,
            DisplayName = DomainRules.Text(displayName, 200, "display_name") };
    }

    public void UpdateProfile(string displayName, string? email)
    {
        var name = DomainRules.Text(displayName, 200, "display_name");
        if (email is { Length: > 320 } || !string.IsNullOrEmpty(email) && !email.Contains('@'))
            throw new DomainException("invalid_email", "Email is invalid.", DomainFailure.InvalidValue);
        DisplayName = name;
        Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
    }
}
