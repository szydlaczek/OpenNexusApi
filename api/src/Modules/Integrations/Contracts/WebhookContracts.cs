using OpenNexus.Modules.Integrations.Domain;
namespace OpenNexus.Modules.Integrations.Contracts;

public sealed record CreateWebhookInput(string Name, string Url, string[] EntityTypes);
public sealed record UpdateWebhookInput(string Name, string Url, string[] EntityTypes, bool IsActive, long? ExpectedVersion = null);
public sealed record WebhookVersionInput(long? ExpectedVersion = null);
public sealed record WebhookResponse(Guid Id, string Name, string Url, string[] EntityTypes, bool IsActive,
    string SponsorIssuer, string SponsorSubject, long Version, long SecretVersion, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static WebhookResponse From(WebhookSubscription s) => new(s.Id, s.Name, s.Url, s.EntityTypes.ToArray(), s.IsActive,
        s.SponsorIssuer, s.SponsorSubject, s.Version, s.SecretVersion, s.CreatedAt, s.UpdatedAt);
}
public sealed record IssuedWebhookResponse(WebhookResponse Subscription, string Secret)
{
    public override string ToString() => $"IssuedWebhookResponse {{ Id = {Subscription.Id}, Secret = [redacted] }}";
}
public sealed record WebhookEventTypeResponse(string EntityType, IReadOnlyList<string> Operations);
public sealed record WebhookDeliveryResponse(Guid Id, Guid SubscriptionId, Guid EventId, string EntityType, string State,
    int Attempts, int CycleAttempts, DateTimeOffset AvailableAt, string? LastError, long Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static WebhookDeliveryResponse From(WebhookDelivery d) => new(d.Id, d.SubscriptionId, d.EventId, d.EntityType, d.State,
        d.Attempts, d.CycleAttempts, d.AvailableAt, d.LastError, d.Version, d.CreatedAt, d.UpdatedAt);
}
public sealed record WebhookAttemptResponse(int Number, DateTimeOffset AttemptedAt, int? HttpStatus, string? Error);
public sealed record WebhookDeliveryDetail(WebhookDeliveryResponse Delivery, IReadOnlyList<WebhookAttemptResponse> Attempts);
