using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Integrations.Domain;

public readonly record struct ProbeJob(Guid Reference);
public enum JobState { Pending, Running, Succeeded, Failed, Cancelled }
public enum JobFailure { Transient, Timeout, Permanent, LeaseExpired }

public sealed class IntegrationJob : TenantEntity, IAggregateRoot
{
    public const string ProbeKind = "probe";
    public const string UserProbeKind = "user-probe";
    public const int ProbeVersion = 1;
    public const int MaxAttempts = 3;
    public const int KeyLimit = 128;

    public string Kind { get; private set; } = ProbeKind;
    public int KindVersion { get; private set; } = ProbeVersion;
    public string? ActorIssuer { get; private set; }
    public string? ActorSubject { get; private set; }
    public Guid Reference { get; private set; }
    public string IdempotencyKey { get; private set; } = null!;
    public DateTimeOffset AvailableAt { get; private set; }
    public JobState State { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? CancellationRequestedAt { get; private set; }
    public JobFailure? Failure { get; private set; }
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

    public static IntegrationJob ScheduleUserProbe(Guid tenant, ProbeJob payload, string issuer, string subject,
        DateTimeOffset availableAt)
    {
        if (string.IsNullOrWhiteSpace(issuer) || issuer.Length > 512 ||
            string.IsNullOrWhiteSpace(subject) || subject.Length > 256)
            throw new DomainException("invalid_probe_actor", "A valid probe actor is required.", DomainFailure.InvalidValue);

        var job = Schedule(tenant, payload, payload.Reference.ToString("N"), availableAt);
        job.Kind = UserProbeKind;
        // Preserve exact external identity semantics, including case and whitespace.
        job.ActorIssuer = issuer;
        job.ActorSubject = subject;
        return job;
    }

    // PostgreSQL stores microseconds. Never truncate a due time into an earlier instant.
    private static DateTimeOffset RoundUp(DateTimeOffset instant) =>
        instant.ToUniversalTime().AddTicks((10 - instant.UtcTicks % 10) % 10);

    public void Claim(DateTimeOffset now)
    {
        if (State != JobState.Pending || Attempts >= MaxAttempts || AvailableAt > now)
            throw new DomainException("job_unavailable", "Job is not available for claim.");

        LeaseUntil = LeaseDeadline(now);
        LeaseToken = Guid.NewGuid();
        Failure = null;
        Attempts++;
        State = JobState.Running;
    }

    private static DateTimeOffset LeaseDeadline(DateTimeOffset now) => RoundUp(now.AddMinutes(1));

    public bool TryRenewLease(Guid token, DateTimeOffset now)
    {
        if (token == Guid.Empty || !HoldsLease(token, now)) return false;
        var next = LeaseDeadline(now);
        if (next <= LeaseUntil) return false;
        LeaseUntil = next;
        return true;
    }

    public bool Cancel(DateTimeOffset now)
    {
        if (State is not (JobState.Pending or JobState.Running)) return false;

        CancellationRequestedAt = now.ToUniversalTime();
        State = JobState.Cancelled;
        Failure = null;
        LeaseToken = null;
        LeaseUntil = null;
        return true;
    }

    public bool RecoverExpiredLease(DateTimeOffset now)
    {
        if (State != JobState.Running || LeaseUntil is null || LeaseUntil > now) return false;
        EndAttempt(JobFailure.LeaseExpired, now);
        return true;
    }

    public void Fail(Guid token, DateTimeOffset now, JobFailure failure)
    {
        if (!HoldsLease(token, now))
            throw new DomainException("job_lease_lost", "The job lease is no longer valid.");
        if (failure is not (JobFailure.Transient or JobFailure.Timeout or JobFailure.Permanent))
            throw new DomainException("invalid_failure", "Invalid attempt failure.");

        EndAttempt(failure, now);
    }

    private void EndAttempt(JobFailure failure, DateTimeOffset now)
    {
        Failure = failure;
        LeaseToken = null;
        LeaseUntil = null;
        State = failure == JobFailure.Permanent || Attempts >= MaxAttempts ? JobState.Failed : JobState.Pending;
        if (State == JobState.Pending)
            AvailableAt = RoundUp(now.AddSeconds(Attempts == 1 ? 5 : 10));
    }

    public bool HoldsLease(Guid token, DateTimeOffset now) =>
        State == JobState.Running && token == LeaseToken && now < LeaseUntil;

    public JobReceipt Complete(Guid token, DateTimeOffset now)
    {
        if (!HoldsLease(token, now))
            throw new DomainException("job_lease_lost", "The job lease is no longer valid.");

        State = JobState.Succeeded;
        LeaseToken = null;
        LeaseUntil = null;
        return new JobReceipt(TenantId, Id);
    }
}

public sealed class JobReceipt : TenantEntity
{
    public Guid JobId { get; private set; }

    private JobReceipt() { }
    internal JobReceipt(Guid tenantId, Guid jobId) : base(tenantId) => JobId = jobId;
}
