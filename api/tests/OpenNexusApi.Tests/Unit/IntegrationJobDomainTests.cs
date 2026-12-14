using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Platform.Domain;

namespace OpenNexusApi.Tests.Unit;

public sealed class IntegrationJobDomainTests
{
    [Fact]
    public void Scheduling_requires_a_tenant_reference_and_bounded_key()
    {
        var tenant = Guid.NewGuid();
        var payload = new ProbeJob(Guid.NewGuid());
        var now = DateTimeOffset.UnixEpoch;
        Assert.Throws<DomainException>(() => IntegrationJob.Schedule(Guid.Empty, payload, "key", now));
        Assert.Throws<DomainException>(() => IntegrationJob.Schedule(tenant, default, "key", now));
        Assert.Throws<DomainException>(() => IntegrationJob.Schedule(tenant, payload, " ", now));
        Assert.Throws<DomainException>(() => IntegrationJob.Schedule(tenant, payload, new string('a', 129), now));
    }

    [Fact]
    public void Early_and_active_claims_leave_attempts_and_token_unchanged()
    {
        var now = DateTimeOffset.UnixEpoch;
        var job = IntegrationJob.Schedule(Guid.NewGuid(), new(Guid.NewGuid()), "key", now.AddTicks(1));
        Assert.Throws<DomainException>(() => job.Claim(now));
        Assert.Equal(0, job.Attempts);
        job.Claim(now.AddTicks(10));
        var token = job.LeaseToken;
        Assert.Throws<DomainException>(() => job.Claim(now.AddSeconds(30)));
        Assert.Equal(1, job.Attempts);
        Assert.Equal(token, job.LeaseToken);
    }

    [Fact]
    public void Expired_lease_must_be_recovered_once_before_another_claim()
    {
        var job = IntegrationJob.Schedule(Guid.NewGuid(), new(Guid.NewGuid()), "key", DateTimeOffset.UnixEpoch);
        job.Claim(DateTimeOffset.UnixEpoch);
        var expiry = job.LeaseUntil!.Value;
        Assert.False(job.RecoverExpiredLease(expiry.AddTicks(-1)));
        Assert.Throws<DomainException>(() => job.Claim(expiry));
        Assert.True(job.RecoverExpiredLease(expiry.AddTicks(1)));
        Assert.False(job.RecoverExpiredLease(expiry.AddSeconds(1)));
        Assert.Equal(expiry.AddSeconds(5).AddTicks(10), job.AvailableAt);
        Assert.Throws<DomainException>(() => job.Claim(expiry.AddSeconds(5)));
        job.Claim(job.AvailableAt);
        Assert.Equal(2, job.Attempts);
        Assert.Null(job.Failure);
    }

    [Fact]
    public void Completion_requires_a_live_lease_and_success_is_terminal()
    {
        var now = DateTimeOffset.UnixEpoch.AddTicks(1);
        var job = IntegrationJob.Schedule(Guid.NewGuid(), new(Guid.NewGuid()), "key", now.AddSeconds(-1));
        Assert.Throws<DomainException>(() => job.Complete(Guid.Empty, now));
        job.Claim(now);
        var token = job.LeaseToken!.Value;
        var expiry = job.LeaseUntil!.Value;
        Assert.Equal(now.AddMinutes(1).AddTicks(9), expiry);
        Assert.Throws<DomainException>(() => job.Complete(Guid.NewGuid(), now));
        Assert.Throws<DomainException>(() => job.Complete(token, expiry));
        var receipt = job.Complete(token, expiry.AddTicks(-1));
        Assert.Equal(job.TenantId, receipt.TenantId);
        Assert.Equal(job.Id, receipt.JobId);
        Assert.Throws<DomainException>(() => job.Claim(expiry));
        Assert.Throws<DomainException>(() => job.Complete(token, now));
    }

    [Fact]
    public void Failure_requires_a_live_token_and_backoff_rounds_up_to_database_precision()
    {
        var now = DateTimeOffset.UnixEpoch;
        var job = IntegrationJob.Schedule(Guid.NewGuid(), new(Guid.NewGuid()), "key", now);
        job.Claim(now);
        var token = job.LeaseToken!.Value;
        Assert.Throws<DomainException>(() => job.Fail(Guid.NewGuid(), now, JobFailure.Transient));
        Assert.Throws<DomainException>(() => job.Fail(token, now.AddMinutes(1), JobFailure.Transient));
        Assert.Throws<DomainException>(() => job.Fail(token, now, JobFailure.LeaseExpired));
        job.Fail(token, now.AddTicks(1), JobFailure.Transient);
        Assert.Equal(now.AddSeconds(5).AddTicks(10), job.AvailableAt);
        Assert.Throws<DomainException>(() => job.Claim(now.AddSeconds(5)));
        job.Claim(job.AvailableAt);
        job.Fail(job.LeaseToken!.Value, job.AvailableAt, JobFailure.Permanent);
        Assert.Throws<DomainException>(() => job.Claim(now.AddHours(1)));
    }

    [Fact]
    public void Cancellation_is_terminal_and_preserves_the_first_request_time_and_claim_count()
    {
        var now = DateTimeOffset.UnixEpoch;
        var job = IntegrationJob.Schedule(Guid.NewGuid(), new(Guid.NewGuid()), "key", now);
        job.Claim(now);
        var token = job.LeaseToken!.Value;
        Assert.True(job.Cancel(now));
        Assert.False(job.Cancel(now.AddSeconds(1)));
        Assert.Equal(now, job.CancellationRequestedAt);
        Assert.Equal(1, job.Attempts);
        Assert.Throws<DomainException>(() => job.Claim(now.AddHours(1)));
        Assert.Throws<DomainException>(() => job.Fail(token, now, JobFailure.Transient));
        Assert.Throws<DomainException>(() => job.Complete(token, now));
    }

    [Fact]
    public void User_probes_require_both_exact_identity_components()
    {
        var tenant = Guid.NewGuid();
        var payload = new ProbeJob(Guid.NewGuid());
        var now = DateTimeOffset.UnixEpoch;
        Assert.Throws<DomainException>(() => IntegrationJob.ScheduleUserProbe(tenant, payload, "", "subject", now));
        Assert.Throws<DomainException>(() => IntegrationJob.ScheduleUserProbe(tenant, payload, "issuer", " ", now));
        var job = IntegrationJob.ScheduleUserProbe(tenant, payload, "Issuer", " Subject ", now);
        Assert.Equal("Issuer", job.ActorIssuer);
        Assert.Equal(" Subject ", job.ActorSubject);
        Assert.NotEqual(IntegrationJob.ProbeKind, job.Kind);
    }
}
