using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Integrations.Domain;

public sealed class WebhookDelivery : TenantEntity, IAggregateRoot
{
    public Guid SubscriptionId { get; private set; }
    public Guid EventId { get; private set; }
    public string EntityType { get; private set; } = "";
    public string Payload { get; private set; } = "";
    public string State { get; private set; } = "Pending";
    public int Attempts { get; private set; }
    public int CycleAttempts { get; private set; }
    public DateTimeOffset AvailableAt { get; private set; }
    public string? LastError { get; private set; }
    public long Version { get; private set; } = 1;
    private WebhookDelivery() { }
    private WebhookDelivery(Guid tenant) : base(tenant) { }
    public static WebhookDelivery Create(Guid tenant, Guid subscription, Guid eventId, string entityType, string payload, DateTimeOffset now) =>
        new(tenant) { SubscriptionId = DomainRules.Identifier(subscription, "subscription_id"), EventId = DomainRules.Identifier(eventId, "event_id"),
            EntityType = DomainRules.Text(entityType, 150, "entity_type"), Payload = DomainRules.Text(payload, 4096, "payload"), AvailableAt = now.ToUniversalTime() };
    public WebhookAttempt Complete(DateTimeOffset now, int? status, string? failure)
    {
        if (State != "Pending" || AvailableAt > now) throw new DomainException("delivery_not_due", "Delivery must be pending and due.");
        if (Version == long.MaxValue || Attempts == int.MaxValue) throw new DomainException("delivery_limit", "Delivery history limit reached.");
        if (failure is not (null or "TransportError" or "Timeout" or "DestinationBlocked" or "SigningKeyUnavailable") ||
            status is not (null or >= 100 and <= 599)) throw new ArgumentOutOfRangeException(nameof(failure));
        Attempts++; CycleAttempts++; Version++;
        var success = status is >= 200 and <= 299 && failure is null;
        var transient = failure is "TransportError" or "Timeout" || status is 408 or 425 or 429 or >= 500 and <= 599;
        LastError = success ? null : failure ?? "HttpRejected";
        State = success ? "Succeeded" : transient && CycleAttempts < 5 ? "Pending" : "Failed";
        AvailableAt = now.AddSeconds(Math.Min(300, Math.Pow(2, CycleAttempts)));
        return WebhookAttempt.Create(TenantId, Id, Attempts, now, status, LastError);
    }
    public void Suspend(string reason)
    {
        if (State != "Pending") throw new DomainException("delivery_not_pending", "Only pending delivery can be suspended.");
        if (reason is not ("AccessRevoked" or "SubscriptionDisabled" or "FilterChanged")) throw new ArgumentOutOfRangeException(nameof(reason));
        if (Version == long.MaxValue) throw new DomainException("delivery_limit", "Delivery history limit reached.");
        State = "Suspended"; LastError = reason; Version++;
    }
    public void Replay(long expectedVersion, DateTimeOffset now)
    {
        WebhookRules.Version(Version, expectedVersion);
        if (State is not ("Failed" or "Suspended")) throw new DomainException("delivery_replay_conflict", "Only failed or suspended delivery can be replayed.");
        State = "Pending"; CycleAttempts = 0; AvailableAt = now.ToUniversalTime(); LastError = null; Version++;
    }
}
public sealed class WebhookAttempt : TenantEntity
{
    public Guid DeliveryId { get; private set; }
    public int Number { get; private set; }
    public DateTimeOffset AttemptedAt { get; private set; }
    public int? HttpStatus { get; private set; }
    public string? Error { get; private set; }
    private WebhookAttempt() { }
    private WebhookAttempt(Guid tenant) : base(tenant) { }
    internal static WebhookAttempt Create(Guid tenant, Guid delivery, int number, DateTimeOffset now, int? status, string? error) =>
        new(tenant) { DeliveryId = delivery, Number = number, AttemptedAt = now.ToUniversalTime(), HttpStatus = status, Error = error };
}
