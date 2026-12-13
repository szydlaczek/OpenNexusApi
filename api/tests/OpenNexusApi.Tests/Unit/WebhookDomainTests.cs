using Microsoft.AspNetCore.DataProtection;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Domain;

namespace OpenNexusApi.Tests.Unit;

public sealed class WebhookDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] Types = ["customers.customer"];
    [Fact]
    public void Subscription_copies_selections_preserves_sponsor_and_rejects_stale_or_invalid_changes_atomically()
    {
        var tenant = Guid.NewGuid(); var selections = Types.ToArray();
        var sub = WebhookSubscription.Create(tenant, Guid.NewGuid(), "ERP", "https://receiver.example/hook", selections, "issuer", "sponsor", "cipher", Now, Types);
        selections[0] = "directory.apikey";
        Assert.Equal(Types, sub.EntityTypes);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)sub.EntityTypes).Clear());
        Assert.Throws<DomainException>(() => sub.Update(2, "Bad", "https://receiver.example", Types, false, Types));
        Assert.Throws<DomainException>(() => sub.Update(1, "Bad", "http://localhost", Types, false, Types));
        Assert.Throws<DomainException>(() => sub.Update(1, "Bad", sub.Url, ["directory.apikey"], false, Types));
        Assert.Equal("ERP", sub.Name); Assert.Equal(1, sub.Version); Assert.True(sub.IsActive);
        sub.Update(1, "Changed", sub.Url, Types, false, Types);
        sub.Rotate(2, "new-cipher");
        Assert.Equal(3, sub.Version); Assert.Equal(2, sub.SecretVersion);
        Assert.Equal("sponsor", sub.SponsorSubject); Assert.Equal("issuer", sub.SponsorIssuer);
        Assert.False(sub.Matches(Types[0], Now.AddSeconds(1)));
    }
    [Theory]
    [InlineData("http://receiver.example")]
    [InlineData("https://127.0.0.1/hook")]
    [InlineData("https://[::1]/hook")]
    [InlineData("https://localhost/hook")]
    [InlineData("https://sub.localhost./hook")]
    [InlineData("https://receiver.example:8443/hook")]
    [InlineData("https://user:password@receiver.example/hook")]
    [InlineData("https://receiver.example/hook?token=secret")]
    [InlineData("https://receiver.example/hook#fragment")]
    [InlineData("file:///etc/passwd")]
    public void Unsafe_destination_shapes_are_rejected_by_the_aggregate(string url) =>
        Assert.Throws<DomainException>(() => WebhookSubscription.Create(Guid.NewGuid(), Guid.NewGuid(), "ERP", url, Types, "issuer", "subject", "cipher", Now, Types));
    [Theory]
    [InlineData(204, null, "Succeeded")]
    [InlineData(302, null, "Failed")]
    [InlineData(400, null, "Failed")]
    [InlineData(401, null, "Failed")]
    [InlineData(408, null, "Pending")]
    [InlineData(425, null, "Pending")]
    [InlineData(429, null, "Pending")]
    [InlineData(503, null, "Pending")]
    [InlineData(null, "TransportError", "Pending")]
    [InlineData(null, "Timeout", "Pending")]
    [InlineData(null, "DestinationBlocked", "Failed")]
    [InlineData(null, "SigningKeyUnavailable", "Failed")]
    public void Outcomes_classify_success_retryable_and_terminal_failures(int? status, string? error, string expected)
    {
        var delivery = New();
        var attempt = delivery.Complete(Now, status, error);
        Assert.Equal(expected, delivery.State); Assert.Equal(1, attempt.Number);
        Assert.Equal(delivery.Id, attempt.DeliveryId); Assert.Equal(delivery.TenantId, attempt.TenantId);
        Assert.Equal(2, delivery.Version);
    }
    [Fact]
    public void Exhaustion_and_replay_bound_each_cycle_preserve_stable_ids_payload_and_attempt_numbers()
    {
        var delivery = New(); var id = delivery.Id; var source = delivery.EventId; var payload = delivery.Payload;
        for (var n = 1; n <= 5; n++)
        {
            var attempt = delivery.Complete(delivery.AvailableAt, 503, null);
            Assert.Equal(n, attempt.Number);
            Assert.Equal(n == 5 ? "Failed" : "Pending", delivery.State);
        }
        Assert.Throws<DomainException>(() => delivery.Replay(1, Now));
        delivery.Replay(6, Now);
        Assert.Equal(0, delivery.CycleAttempts); Assert.Equal(5, delivery.Attempts);
        Assert.Equal(6, delivery.Complete(Now, 200, null).Number);
        Assert.Equal("Succeeded", delivery.State);
        Assert.Throws<DomainException>(() => delivery.Replay(delivery.Version, Now));
        Assert.Equal(id, delivery.Id); Assert.Equal(source, delivery.EventId); Assert.Equal(payload, delivery.Payload);
    }
    [Fact]
    public void Suspension_does_not_consume_a_network_attempt_and_requires_explicit_replay()
    {
        var delivery = New(); delivery.Suspend("AccessRevoked");
        Assert.Equal(0, delivery.Attempts); Assert.Equal("Suspended", delivery.State);
        Assert.Throws<DomainException>(() => delivery.Complete(Now, 200, null));
        delivery.Replay(2, Now); Assert.Equal("Pending", delivery.State);
        Assert.Throws<ArgumentOutOfRangeException>(() => delivery.Complete(Now, null, "exception containing a secret"));
        Assert.Equal(0, delivery.Attempts);
    }
    [Fact]
    public void Signing_has_a_fixed_independent_vector_and_protection_is_bound_to_tenant_and_subscription()
    {
        Assert.Equal("v1=d0e79cce60bc0aa06c8229996634914733dc7e5a3e12800d120106023a803560",
            WebhookSecrets.Sign("whsec_test-vector", "1700000000", """{"eventId":"abc"}"""));
        var secrets = new WebhookSecrets(new EphemeralDataProtectionProvider());
        var tenant = Guid.NewGuid(); var id = Guid.NewGuid(); var secret = secrets.Generate();
        Assert.Equal(49, secret.Length); Assert.NotEqual(secret, secrets.Generate());
        var cipher = secrets.Protect(tenant, id, secret); Assert.DoesNotContain(secret, cipher);
        Assert.Equal(secret, secrets.Unprotect(tenant, id, cipher));
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => secrets.Unprotect(Guid.NewGuid(), id, cipher));
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => secrets.Unprotect(tenant, Guid.NewGuid(), cipher));
    }
    private static WebhookDelivery New() => WebhookDelivery.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Types[0], "{}", Now);
}
