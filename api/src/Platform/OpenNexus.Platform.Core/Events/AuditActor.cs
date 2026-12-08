namespace OpenNexus.Platform.Core.Events;

public sealed record AuditActor(string? Issuer, string? Subject, string CorrelationId)
{
    public static AuditActor System => new(null, null, global::System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N"));
}

public interface IAuditActor
{
    AuditActor Current { get; }
}

// Only this sealed infrastructure message can bypass application-request middleware.
// It carries no tenant, credentials, CLR type name, or mutable business payload.
public sealed record RecordedChange(Guid EventId);
