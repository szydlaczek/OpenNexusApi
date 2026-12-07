using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Directory.Domain;

public sealed record UserIdentity
{
    public string Issuer { get; }
    public string Subject { get; }

    public UserIdentity(string issuer, string subject)
    {
        // Identity comparisons are exact; whitespace is not silently normalized.
        DomainRules.Text(issuer, 512, "issuer");
        DomainRules.Text(subject, 256, "subject");
        Issuer = issuer;
        Subject = subject;
    }
}
