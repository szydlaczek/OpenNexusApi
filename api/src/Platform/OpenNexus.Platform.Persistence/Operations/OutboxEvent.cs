namespace OpenNexus.Platform.Persistence.Operations;

public sealed class OutboxEvent
{
    private OutboxEvent() { }
    public Guid EventId { get; private set; }
    public string State { get; private set; } = "Pending";
    public int Attempts { get; private set; }
    public DateTimeOffset AvailableAt { get; private set; }
    public DateTimeOffset? QueuedAt { get; private set; }
    // Error codes only: exception messages can contain connection strings or business data.
    public string? LastError { get; private set; }
    public static OutboxEvent Create(AuditEntry entry) => new() { EventId = entry.Id, AvailableAt = entry.OccurredAt };
    public void Queued() { State = "Queued"; Attempts++; QueuedAt = DateTimeOffset.UtcNow; LastError = null; }
    public void Failed(int maxAttempts)
    {
        Attempts++;
        State = Attempts >= maxAttempts ? "Failed" : "Pending";
        AvailableAt = DateTimeOffset.UtcNow.AddSeconds(Math.Min(300, Math.Pow(2, Math.Min(Attempts, 9))));
        LastError = "DeliveryHandoffFailed";
    }
    public void Replay()
    {
        State = "Pending"; Attempts = 0; AvailableAt = DateTimeOffset.UtcNow; QueuedAt = null; LastError = null;
    }
}

public sealed class EventReceipt
{
    private EventReceipt() { }
    public Guid EventId { get; private set; }
    public DateTimeOffset ReceivedAt { get; private set; }
}
