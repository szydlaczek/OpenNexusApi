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
}
