using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Integrations.Contracts;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Permissions;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Events;
using OpenNexusApi.Tests.Infrastructure;

namespace OpenNexusApi.Tests.Integration;

public sealed class WebhookTestClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan span) => now += span;
}
public sealed class CapturingWebhookTransport : IWebhookTransport
{
    public ConcurrentQueue<WebhookPacket> Packets { get; } = new();
    public Func<WebhookPacket, CancellationToken, Task<WebhookHttpResult>> Outcome { get; set; } = (_, _) => Task.FromResult(new WebhookHttpResult(204, null));
    public async Task<WebhookHttpResult> SendAsync(WebhookPacket packet, CancellationToken ct)
    { Packets.Enqueue(packet); return await Outcome(packet, ct); }
}
public sealed class WebhookFixture : ApiFixture
{
    public WebhookTestClock Clock { get; } = new();
    public CapturingWebhookTransport Transport { get; } = new();
    public WebhookFixture()
    {
        EnableOutboxWorker = false; CredentialTime = Clock;
        ConfigureServices = services =>
        {
            services.RemoveAll<IWebhookTransport>();
            services.AddSingleton<IWebhookTransport>(Transport);
        };
    }
}
public sealed partial class WebhookTests(WebhookFixture fixture) : IClassFixture<WebhookFixture>, IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        fixture.Transport.Outcome = (_, _) => Task.FromResult(new WebhookHttpResult(204, null));
        fixture.Clock.Advance(TimeSpan.FromDays(1));
        for (var n = 0; n < 1000 && await Dispatch(); n++) { }
    }
    public Task DisposeAsync() => Task.CompletedTask;
    private const string Root = "/api/webhooks";
    private const string Url = "https://receiver.example/hooks/crm";
    private static IEnumerable<string> Admin => WebhookPermissions.All.Concat(DirectoryPermissions.All).Concat(CustomerPermissions.All);
    private static string[] Entities => ["customers.customer"];
    private async Task<IssuedWebhookResponse> Issue(HttpClient admin) => await Read<IssuedWebhookResponse>(
        await admin.PostAsJsonAsync(Root, new CreateWebhookInput("ERP", Url, Entities)), HttpStatusCode.Created);
    private async Task<Guid> Event(HttpClient admin, Guid tenant)
    {
        var customer = await Read<CustomerResponse>(await admin.PostAsJsonAsync("/api/customers", new CustomerInput("Secret personal name", Email: "private@example.test")), HttpStatusCode.Created);
        await using var db = fixture.OperationsContext();
        return await db.Audit.Where(a => a.EntityId == customer.Id && a.TenantId == tenant).Select(a => a.Id).SingleAsync();
    }
    private async Task Receive(Guid eventId)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<Wolverine.IMessageBus>().InvokeAsync(new RecordedChange(eventId));
    }
    private async Task<bool> Dispatch()
    {
        using var scope = fixture.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<WebhookDeliveryProcessor>().DispatchOneAsync(default);
    }
    private async Task<WebhookDeliveryResponse> Delivery(HttpClient admin, Guid subscription)
    {
        var list = (await admin.GetFromJsonAsync<PagedResult<WebhookDeliveryResponse>>(Root + "/deliveries?subscriptionId=" + subscription))!;
        return Assert.Single(list.Items);
    }
    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    [Fact]
    public async Task Canonical_events_fan_out_once_and_dispatch_a_verifiable_minimal_payload_without_an_http_context()
    {
        fixture.Transport.Outcome = (_, _) => Task.FromResult(new WebhookHttpResult(204, null));
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(admin); var eventId = await Event(admin, tenant);
        await Task.WhenAll(Receive(eventId), Receive(eventId), Receive(eventId));
        var delivery = await Delivery(admin, issued.Subscription.Id);
        Assert.Equal(eventId, delivery.EventId); Assert.Equal("Pending", delivery.State);
        Assert.True(await Dispatch());
        var packet = fixture.Transport.Packets.Single(p => p.DeliveryId == delivery.Id);
        var computed = HMACSHA256.HashData(Encoding.UTF8.GetBytes(issued.Secret), Encoding.UTF8.GetBytes(packet.Timestamp + "." + packet.Payload));
        Assert.Equal("v1=" + Convert.ToHexStringLower(computed), packet.Signature);
        Assert.Equal(delivery.Id, packet.DeliveryId); Assert.Equal(eventId, packet.EventId);
        using var payload = JsonDocument.Parse(packet.Payload);
        Assert.Equal(7, payload.RootElement.EnumerateObject().Count());
        Assert.Equal(tenant, payload.RootElement.GetProperty("tenantId").GetGuid());
        Assert.DoesNotContain("private@example.test", packet.Payload); Assert.DoesNotContain("Secret personal name", packet.Payload);
        Assert.DoesNotContain("actor", packet.Payload, StringComparison.OrdinalIgnoreCase);
        var result = (await admin.GetFromJsonAsync<WebhookDeliveryDetail>(Root + "/deliveries/" + delivery.Id))!;
        Assert.Equal("Succeeded", result.Delivery.State); Assert.Equal(204, Assert.Single(result.Attempts).HttpStatus);
        await Receive(eventId);
        Assert.Equal(1, (await Delivery(admin, issued.Subscription.Id)).Attempts);
        await using var db = fixture.IntegrationsContext(tenant);
        Assert.Single(await db.Receipts.ToArrayAsync());
    }

    [Fact]
    public async Task Administration_uses_safe_reads_one_time_encrypted_secrets_and_optimistic_versions()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(admin); var id = issued.Subscription.Id;
        Assert.DoesNotContain(issued.Secret, issued.ToString());
        await using var db = fixture.IntegrationsContext(tenant);
        var stored = await db.Subscriptions.SingleAsync();
        Assert.NotEqual(issued.Secret, stored.ProtectedSecret); Assert.DoesNotContain(issued.Secret, stored.ProtectedSecret);
        var response = await admin.GetAsync(Root + "/" + id); Assert.True(response.Headers.CacheControl?.NoStore);
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(issued.Secret, json); Assert.DoesNotContain("protectedSecret", json, StringComparison.OrdinalIgnoreCase);
        var updated = await Read<WebhookResponse>(await admin.PutAsJsonAsync(Root + "/" + id, new UpdateWebhookInput("Changed", Url, Entities, true, 1)), HttpStatusCode.OK);
        Assert.Equal(2, updated.Version);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync(Root + "/" + id, new UpdateWebhookInput("Stale", Url, Entities, false, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(Root + "/" + id + "/rotate", new WebhookVersionInput())).StatusCode);
        var rotated = await Read<IssuedWebhookResponse>(await admin.PostAsJsonAsync(Root + "/" + id + "/rotate", new WebhookVersionInput(2)), HttpStatusCode.OK);
        Assert.NotEqual(issued.Secret, rotated.Secret); Assert.Equal(3, rotated.Subscription.Version); Assert.Equal(2, rotated.Subscription.SecretVersion);
        var eventId = await Event(admin, tenant); await Receive(eventId); Assert.True(await Dispatch());
        var packet = fixture.Transport.Packets.Single(p => p.EventId == eventId);
        Assert.Equal(WebhookSecrets.Sign(rotated.Secret, packet.Timestamp, packet.Payload), packet.Signature);
        Assert.NotEqual(WebhookSecrets.Sign(issued.Secret, packet.Timestamp, packet.Payload), packet.Signature);
        await using var evidence = fixture.OperationsContext();
        var audit = await evidence.Audit.Where(a => a.EntityId == id).ToArrayAsync();
        Assert.Equal(3, audit.Length);
        Assert.DoesNotContain(issued.Secret, JsonSerializer.Serialize(audit));
        Assert.DoesNotContain(stored.ProtectedSecret, JsonSerializer.Serialize(audit));
    }
}
