using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenNexus.Modules.Contacts.Permissions;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Integrations.Contracts;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Events;
using OpenNexusApi.Operations;
using Wolverine;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class WebhookTests
{
    [Fact]
    public async Task Exhausted_retries_and_authorized_replay_keep_ids_payload_and_prior_attempt_history()
    {
        fixture.Transport.Outcome = (_, _) => Task.FromResult(new WebhookHttpResult(503, null));
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(admin); var source = await Event(admin, tenant); await Receive(source);
        var delivery = await Delivery(admin, issued.Subscription.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(Root + "/deliveries/" + delivery.Id + "/retry", new WebhookVersionInput(1))).StatusCode);
        for (var n = 1; n <= 5; n++)
        {
            Assert.True(await Dispatch());
            var current = await Delivery(admin, issued.Subscription.Id);
            Assert.Equal(n, current.Attempts); Assert.Equal(n == 5 ? "Failed" : "Pending", current.State);
            if (n < 5) { Assert.False(await Dispatch()); fixture.Clock.Advance(TimeSpan.FromMinutes(10)); }
        }
        Assert.False(await Dispatch());
        var failed = await Delivery(admin, issued.Subscription.Id);
        var path = Root + "/deliveries/" + delivery.Id + "/retry";
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(path, new WebhookVersionInput())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(path, new WebhookVersionInput(1))).StatusCode);
        var replay = await Read<WebhookDeliveryResponse>(await admin.PostAsJsonAsync(path, new WebhookVersionInput(failed.Version)), HttpStatusCode.OK);
        Assert.Equal(delivery.Id, replay.Id); Assert.Equal(source, replay.EventId); Assert.Equal(0, replay.CycleAttempts); Assert.Equal(5, replay.Attempts);
        fixture.Transport.Outcome = (_, _) => Task.FromResult(new WebhookHttpResult(204, null));
        Assert.True(await Dispatch());
        var detail = (await admin.GetFromJsonAsync<WebhookDeliveryDetail>(Root + "/deliveries/" + delivery.Id))!;
        Assert.Equal("Succeeded", detail.Delivery.State); Assert.Equal(6, detail.Attempts.Count);
        var packets = fixture.Transport.Packets.Where(p => p.DeliveryId == delivery.Id).ToArray();
        Assert.Equal(6, packets.Length); Assert.Single(packets.Select(p => p.Payload).Distinct());
        Assert.Single(packets.Select(p => p.EventId).Distinct()); Assert.True(packets.Select(p => p.Timestamp).Distinct().Count() > 1);
    }
    [Theory]
    [InlineData("role", "AccessRevoked")]
    [InlineData("membership", "AccessRevoked")]
    [InlineData("tenant", "AccessRevoked")]
    [InlineData("disabled", "SubscriptionDisabled")]
    [InlineData("filter", "FilterChanged")]
    public async Task Dispatch_rechecks_sponsor_tenant_and_configuration_without_network_on_denial(string change, string expected)
    {
        var tenant = Guid.NewGuid(); using var sponsor = fixture.Client(tenant, Admin.Concat([ContactPermissions.Read]));
        using var admin = fixture.Client(tenant, Admin.Concat([ContactPermissions.Read]));
        var issued = await Issue(sponsor); var source = await Event(admin, tenant); await Receive(source);
        var delivery = await Delivery(admin, issued.Subscription.Id);
        if (change is "disabled" or "filter")
            await Read<WebhookResponse>(await admin.PutAsJsonAsync(Root + "/" + issued.Subscription.Id,
                new UpdateWebhookInput("Changed", Url, change == "filter" ? ["contacts.contact"] : Entities, change != "disabled", 1)), HttpStatusCode.OK);
        else if (change == "tenant")
            await Read<TenantResponse>(await admin.PutAsJsonAsync("/api/tenants/" + tenant, new UpdateTenantInput("Disabled", false, 1)), HttpStatusCode.OK);
        else
        {
            var me = (await sponsor.GetFromJsonAsync<MeResponse>("/api/me"))!;
            var member = (await admin.GetFromJsonAsync<PagedResult<MembershipResponse>>("/api/memberships"))!.Items.Single(m => m.UserId == me.Profile.Id);
            if (change == "membership")
                await Read<MembershipResponse>(await admin.PutAsJsonAsync("/api/memberships/" + member.Id, new UpdateMembershipInput(false, member.RoleIds, 1)), HttpStatusCode.OK);
            else
            {
                var role = (await admin.GetFromJsonAsync<RoleResponse>("/api/roles/" + Assert.Single(member.RoleIds)))!;
                await Read<RoleResponse>(await admin.PutAsJsonAsync("/api/roles/" + role.Id,
                    new UpdateRoleInput(role.Name, role.Permissions.Where(p => p != CustomerPermissions.Read).ToArray(), 1)), HttpStatusCode.OK);
            }
        }
        Assert.True(await Dispatch());
        await using var verify = fixture.IntegrationsContext(tenant);
        var current = await verify.Deliveries.SingleAsync(d => d.Id == delivery.Id);
        Assert.Equal("Suspended", current.State); Assert.Equal(expected, current.LastError); Assert.Equal(0, current.Attempts);
        Assert.DoesNotContain(fixture.Transport.Packets, p => p.DeliveryId == delivery.Id);
    }
    [Fact]
    public async Task Disabled_subscription_can_resume_only_by_explicit_authorized_replay_after_enable()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(admin); var source = await Event(admin, tenant); await Receive(source);
        await Read<WebhookResponse>(await admin.PutAsJsonAsync(Root + "/" + issued.Subscription.Id, new UpdateWebhookInput("Paused", Url, Entities, false, 1)), HttpStatusCode.OK);
        Assert.True(await Dispatch()); var suspended = await Delivery(admin, issued.Subscription.Id);
        var retry = Root + "/deliveries/" + suspended.Id + "/retry";
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(retry, new WebhookVersionInput(suspended.Version))).StatusCode);
        await Read<WebhookResponse>(await admin.PutAsJsonAsync(Root + "/" + issued.Subscription.Id, new UpdateWebhookInput("Enabled", Url, Entities, true, 2)), HttpStatusCode.OK);
        Assert.False(await Dispatch());
        await Read<WebhookDeliveryResponse>(await admin.PostAsJsonAsync(retry, new WebhookVersionInput(suspended.Version)), HttpStatusCode.OK);
        Assert.True(await Dispatch());
        Assert.Equal("Succeeded", (await Delivery(admin, issued.Subscription.Id)).State);
    }
    [Fact]
    public async Task Concurrent_workers_skip_locked_delivery_and_commit_one_attempt()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(admin); var source = await Event(admin, tenant); await Receive(source);
        var delivery = await Delivery(admin, issued.Subscription.Id);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Transport.Outcome = async (_, ct) => { started.TrySetResult(); await release.Task.WaitAsync(ct); return new(204, null); };
        var first = Dispatch();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(await Dispatch().WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { release.TrySetResult(); }
        Assert.True(await first);
        Assert.Single(fixture.Transport.Packets, p => p.DeliveryId == delivery.Id);
        Assert.Equal(1, (await Delivery(admin, issued.Subscription.Id)).Attempts);
    }
    [Fact]
    public async Task Ambiguous_external_acceptance_can_repeat_but_uses_the_same_idempotency_identity_after_rollback()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(admin); var source = await Event(admin, tenant); await Receive(source);
        var delivery = await Delivery(admin, issued.Subscription.Id);
        fixture.Transport.Outcome = (_, _) => throw new InvalidOperationException("Simulated process failure after remote acceptance");
        await Assert.ThrowsAsync<InvalidOperationException>(Dispatch);
        Assert.Equal(0, (await Delivery(admin, issued.Subscription.Id)).Attempts);
        fixture.Transport.Outcome = (_, _) => Task.FromResult(new WebhookHttpResult(204, null));
        Assert.True(await Dispatch());
        var packets = fixture.Transport.Packets.Where(p => p.DeliveryId == delivery.Id).ToArray();
        Assert.Equal(2, packets.Length); Assert.Single(packets.Select(p => p.Payload).Distinct());
        Assert.Equal(1, (await Delivery(admin, issued.Subscription.Id)).Attempts);
    }
    [Fact]
    public async Task Intake_failure_rolls_back_receipt_deliveries_audit_and_operational_receipt_then_can_retry()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(admin); var source = await Event(admin, tenant);
        using var failing = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<IntegrationsDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<IntegrationsDbContext>>();
            services.AddDbContext<IntegrationsDbContext>(o => o.UseNpgsql(fixture.ConnectionString,
                pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "integrations")).AddInterceptors(new FailAfterSave()));
        }));
        using (var scope = failing.Services.CreateScope())
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync(new RecordedChange(source)));
        await using (var db = fixture.IntegrationsContext(tenant))
        {
            Assert.Empty(await db.Deliveries.ToArrayAsync()); Assert.Empty(await db.Receipts.ToArrayAsync());
        }
        await using (var ops = fixture.OperationsContext())
        {
            Assert.False(await ops.Receipts.AnyAsync(r => r.EventId == source));
            Assert.Empty(await ops.Audit.Where(a => a.TenantId == tenant && a.EntityType == "integrations.webhookdelivery").ToArrayAsync());
        }
        await Receive(source);
        Assert.Equal("Pending", (await Delivery(admin, issued.Subscription.Id)).State);
        Assert.True(await Dispatch());
    }
    [Fact]
    public async Task New_worker_recovers_persisted_pending_work_and_native_outbox_reaches_webhook_delivery()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(admin); var source = await Event(admin, tenant);
        await using var running = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHostedService<OutboxWorker>(); services.AddHostedService<WebhookWorker>();
        }));
        using var client = running.CreateClient(); client.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        await WaitUntil(() => Task.FromResult(fixture.Transport.Packets.Any(p => p.EventId == source)), TimeSpan.FromSeconds(35));
        var delivery = await Delivery(client, issued.Subscription.Id);
        await WaitUntil(async () =>
        {
            var current = await Delivery(client, issued.Subscription.Id);
            return current.State == "Succeeded";
        }, TimeSpan.FromSeconds(10));
        Assert.Single(fixture.Transport.Packets, p => p.EventId == source);
        await using var db = fixture.OperationsContext();
        Assert.True(await db.Receipts.AnyAsync(r => r.EventId == source));
    }
    [Fact]
    public async Task Global_admin_and_pre_subscription_events_never_fan_out_and_missing_signing_keys_fail_closed()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var old = await Event(admin, tenant); var issued = await Issue(admin); await Receive(old);
        await using (var ops = fixture.OperationsContext())
        {
            var adminEvents = await ops.Audit.Where(a => a.EntityId == issued.Subscription.Id).Select(a => a.Id).ToArrayAsync();
            foreach (var id in adminEvents) await Receive(id);
        }
        await using (var db = fixture.IntegrationsContext(tenant)) Assert.Empty(await db.Deliveries.ToArrayAsync());
        var source = await Event(admin, tenant); await Receive(source);
        await using (var db = fixture.IntegrationsContext(tenant))
        {
            var sub = await db.Subscriptions.SingleAsync();
            db.Entry(sub).Property(s => s.ProtectedSecret).CurrentValue = "unrecoverable";
            await db.SaveChangesAsync();
        }
        Assert.True(await Dispatch());
        var failed = await Delivery(admin, issued.Subscription.Id);
        Assert.Equal("Failed", failed.State); Assert.Equal("SigningKeyUnavailable", failed.LastError);
        Assert.DoesNotContain(fixture.Transport.Packets, p => p.EventId == source);
    }
    private sealed class FailAfterSave : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data, int result, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated subscriber store failure");
    }
    private static async Task WaitUntil(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var limit = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < limit) { if (await condition()) return; await Task.Delay(100); }
        Assert.Fail("Timed out waiting for persisted webhook effect.");
    }
}
