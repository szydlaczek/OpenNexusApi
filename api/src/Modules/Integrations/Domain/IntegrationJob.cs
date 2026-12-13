using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Integrations.Domain;

public readonly record struct ProbeJob(Guid Reference);
public enum JobState { Pending, Running }

public sealed class IntegrationJob : TenantEntity, IAggregateRoot
{
    public const string ProbeKind = "probe";
    public const int ProbeVersion = 1;
    public const int KeyLimit = 128;

    public string Kind { get; private set; } = ProbeKind;
    public int KindVersion { get; private set; } = ProbeVersion;
    public Guid Reference { get; private set; }
    public string IdempotencyKey { get; private set; } = null!;
    public DateTimeOffset AvailableAt { get; private set; }
    public JobState State { get; private set; }
    public int Attempts { get; private set; }
    public Guid? LeaseToken { get; private set; }
    public DateTimeOffset? LeaseUntil { get; private set; }

    private IntegrationJob() { }
    private IntegrationJob(Guid tenant) : base(tenant) { }

    public static IntegrationJob Schedule(Guid tenant, ProbeJob payload, string key, DateTimeOffset availableAt) =>
        new(tenant)
        {
            Reference = DomainRules.Identifier(payload.Reference, "reference"),
            IdempotencyKey = DomainRules.Text(key, KeyLimit, "idempotency_key"),
            AvailableAt = RoundUp(availableAt)
        };

    // PostgreSQL stores microseconds. Never truncate a due time into an earlier instant.
    private static DateTimeOffset RoundUp(DateTimeOffset instant) =>
        instant.ToUniversalTime().AddTicks((10 - instant.UtcTicks % 10) % 10);

    public void Claim(DateTimeOffset now)
    {
        if (AvailableAt > now || (State == JobState.Running && LeaseUntil > now))
            throw new DomainException("job_unavailable", "Job is not available for claim.");

        LeaseUntil = RoundUp(now.AddMinutes(1));
        LeaseToken = Guid.NewGuid();
        Attempts++;
        State = JobState.Running;
    }
}
