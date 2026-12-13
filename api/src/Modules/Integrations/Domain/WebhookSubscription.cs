using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Integrations.Domain;

public sealed class WebhookSubscription : TenantEntity, IAggregateRoot
{
    private string[] _entityTypes = [];
    public string Name { get; private set; } = "";
    public string Url { get; private set; } = "";
    public IReadOnlyList<string> EntityTypes => Array.AsReadOnly(_entityTypes);
    public string SponsorIssuer { get; private set; } = "";
    public string SponsorSubject { get; private set; } = "";
    public string ProtectedSecret { get; private set; } = "";
    public DateTimeOffset StartsAt { get; private set; }
    public bool IsActive { get; private set; } = true;
    public long Version { get; private set; } = 1;
    public long SecretVersion { get; private set; } = 1;
    private WebhookSubscription() { }
    private WebhookSubscription(Guid tenant, Guid id) : base(tenant, id) { }
    public static WebhookSubscription Create(Guid tenant, Guid id, string name, string url, IEnumerable<string> entities,
        string issuer, string subject, string protectedSecret, DateTimeOffset now, IReadOnlyCollection<string> eligible)
    {
        var title = DomainRules.Text(name, 200, "webhook_name");
        var destination = WebhookRules.Destination(url);
        var selections = WebhookRules.Entities(entities, eligible);
        return new(tenant, id) { Name = title, Url = destination, _entityTypes = selections,
            SponsorIssuer = DomainRules.Text(issuer, 512, "sponsor_issuer"),
            SponsorSubject = DomainRules.Text(subject, 256, "sponsor_subject"),
            ProtectedSecret = DomainRules.Text(protectedSecret, 8192, "protected_secret"), StartsAt = now.ToUniversalTime() };
    }
    public void Update(long expectedVersion, string name, string url, IEnumerable<string> entities, bool active, IReadOnlyCollection<string> eligible)
    {
        WebhookRules.Version(Version, expectedVersion);
        var title = DomainRules.Text(name, 200, "webhook_name");
        var destination = WebhookRules.Destination(url);
        var selections = WebhookRules.Entities(entities, eligible);
        Name = title; Url = destination; _entityTypes = selections; IsActive = active; Version++;
    }
    public void Rotate(long expectedVersion, string protectedSecret)
    {
        WebhookRules.Version(Version, expectedVersion);
        var value = DomainRules.Text(protectedSecret, 8192, "protected_secret");
        if (SecretVersion == long.MaxValue || value == ProtectedSecret) throw new DomainException("rotation_conflict", "A new signing secret is required.");
        ProtectedSecret = value; SecretVersion++; Version++;
    }
    public bool Matches(string entityType, DateTimeOffset occurredAt) => IsActive && StartsAt <= occurredAt && _entityTypes.Contains(entityType);
}
