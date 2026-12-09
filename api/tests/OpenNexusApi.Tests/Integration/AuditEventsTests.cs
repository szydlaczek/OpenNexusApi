using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenNexus.Modules.Activities.Contracts;
using OpenNexus.Modules.Activities.Permissions;
using OpenNexus.Modules.Contacts.Contracts;
using OpenNexus.Modules.Contacts.Domain;
using OpenNexus.Modules.Contacts.Permissions;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Domain;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Events;
using OpenNexus.Platform.Persistence.Operations;
using OpenNexusApi.Operations;
using OpenNexusApi.Tests.Infrastructure;
using Wolverine;
using Wolverine.Persistence.Durability;
using Wolverine.Persistence.Durability.DeadLetterManagement;

namespace OpenNexusApi.Tests.Integration;

// Dedicated fixture: deterministic source relay tests, real native Wolverine/Rabbit receiver.
public sealed class AuditEventsTests(AuditEventsFixture fixture) : IClassFixture<AuditEventsFixture>
{
    private static IEnumerable<string> All => CustomerPermissions.All.Concat(ContactPermissions.All)
        .Concat(ActivityPermissions.All).Concat(MetadataPermissions.All).Concat(OperationsPermissions.All);

    [Fact]
    public async Task Customer_crud_has_atomic_metadata_only_audit_and_source_events()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        using var fields = JsonDocument.Parse("{\"private_key\":\"secret-custom-value\"}");
        var input = new CustomerInput("Secret customer name", "private@example.org", CustomFields: fields.RootElement);
        var response = await client.PostAsJsonAsync("/api/customers", input);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var customer = (await response.Content.ReadFromJsonAsync<CustomerResponse>())!;
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/customers/{customer.Id}", new UpdateCustomerInput("Changed secret name", input.Email, input.Phone, input.Status, input.CustomFields, customer.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/customers/{customer.Id}?expectedVersion=2")).StatusCode);
        var page = (await client.GetFromJsonAsync<PagedResult<AuditResponse>>($"/api/audit?entityId={customer.Id}"))!;
        Assert.Equal(3, page.TotalCount);
        Assert.Equal(new[] { "Created", "Deleted", "Updated" }, page.Items.Select(e => e.Operation).Order().ToArray());
        foreach (var e in page.Items)
        {
            Assert.Equal(tenant, e.TenantId);
            Assert.Equal("customers.customer", e.EntityType);
            Assert.Equal(ApiFixture.Issuer, e.ActorIssuer);
            Assert.NotNull(e.ActorSubject);
            Assert.Equal(TimeSpan.Zero, e.OccurredAt.Offset);
            Assert.False(string.IsNullOrWhiteSpace(e.CorrelationId));
        }
        Assert.Contains("Name", page.Items.Single(e => e.Operation == "Updated").ChangedProperties);
        Assert.Contains("CustomFields", page.Items.Single(e => e.Operation == "Created").ChangedProperties);
        var json = JsonSerializer.Serialize(page);
        Assert.DoesNotContain("private@example.org", json);
        Assert.DoesNotContain("secret-custom-value", json);
        Assert.DoesNotContain("private_key", json);
        Assert.DoesNotContain("Secret customer name", json);
        await using var db = fixture.OperationsContext();
        var ids = page.Items.Select(e => e.Id).ToArray();
        Assert.Equal(3, await db.Outbox.CountAsync(e => ids.Contains(e.EventId)));
        Assert.Equal(3, (await client.GetFromJsonAsync<PagedResult<EventResponse>>("/api/events?status=Pending"))!.Items.Count(e => e.EntityId == customer.Id));
    }

    [Theory]
    [InlineData("contacts", "contacts.contact")]
    [InlineData("activities", "activities.activity")]
    [InlineData("metadata", "metadata.customfielddefinition")]
    public async Task Every_module_write_has_evidence_and_outbox(string module, string entityType)
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        HttpResponseMessage response = module switch
        {
            "contacts" => await client.PostAsJsonAsync("/api/contacts", new ContactInput("Ada", "Example")),
            "activities" => await client.PostAsJsonAsync("/api/activities", new ActivityInput("Call")),
            _ => await client.PostAsJsonAsync("/api/custom-field-definitions", new CreateFieldInput("customers.customer", "flag", "Boolean", new("Flag")))
        };
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = body.GetProperty("id").GetGuid();
        await using var db = fixture.OperationsContext();
        var audit = await db.Audit.SingleAsync(e => e.EntityId == id && e.EntityType == entityType);
        Assert.Equal(tenant, audit.TenantId);
        Assert.Equal("Created", audit.Operation);
        Assert.True(await db.Outbox.AnyAsync(e => e.EventId == audit.Id));
    }

    [Fact]
    public async Task Provisioning_and_global_profiles_use_actual_tenant_and_exact_actor_identity()
    {
        var selectedTenant = Guid.NewGuid();
        using var admin = fixture.IdentityClient(ApiFixture.ProvisioningSubject, selectedTenant);
        var response = await admin.PostAsJsonAsync("/api/tenants", new CreateTenantInput("Provisioned tenant"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var tenant = (await response.Content.ReadFromJsonAsync<TenantResponse>())!;
        await using var db = fixture.OperationsContext();
        var entries = await db.Audit.Where(e => e.TenantId == tenant.Id).ToArrayAsync();
        Assert.Contains(entries, e => e.EntityType == "directory.tenant" && e.EntityId == tenant.Id);
        Assert.Contains(entries, e => e.EntityType == "directory.membership");
        Assert.All(entries, e => Assert.Equal(ApiFixture.ProvisioningSubject, e.ActorSubject));
        Assert.DoesNotContain(entries, e => e.TenantId == selectedTenant);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/tenants/{tenant.Id}", new UpdateTenantInput("Disabled", false, ExpectedVersion: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/tenants/{tenant.Id}", new UpdateTenantInput("Restored", true, ExpectedVersion: 2))).StatusCode);
        var tenantHistory = await db.Audit.Where(e => e.EntityType == "directory.tenant" && e.EntityId == tenant.Id).ToArrayAsync();
        Assert.Equal(3, tenantHistory.Length);
        Assert.All(tenantHistory, e => Assert.Equal(tenant.Id, e.TenantId));

        var subject = Guid.NewGuid().ToString();
        using var identity = fixture.IdentityClient(subject);
        Assert.Equal(HttpStatusCode.OK, (await identity.PutAsJsonAsync("/api/me", new ProfileInput("Hidden name", "hidden@example.org", ExpectedVersion: 0))).StatusCode);
        var personal = (await identity.GetFromJsonAsync<PagedResult<AuditResponse>>("/api/audit/me"))!;
        var entry = Assert.Single(personal.Items);
        Assert.Null(entry.TenantId);
        Assert.Equal(subject, entry.ActorSubject);
        Assert.Equal("directory.userprofile", entry.EntityType);
        using var otherIssuer = fixture.IdentityClient(subject, issuer: ApiFixture.OtherIssuer);
        Assert.Empty((await otherIssuer.GetFromJsonAsync<PagedResult<AuditResponse>>("/api/audit/me"))!.Items);
        using var otherSubject = fixture.IdentityClient(Guid.NewGuid().ToString());
        Assert.Empty((await otherSubject.GetFromJsonAsync<PagedResult<AuditResponse>>("/api/audit/me"))!.Items);
        using var owner = fixture.IdentityClient(ApiFixture.ProvisioningSubject, tenant.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/audit/{entry.Id}")).StatusCode);
    }

    [Fact]
    public async Task Audit_and_replay_require_database_grants_and_cannot_cross_tenants()
    {
        var tenant = Guid.NewGuid();
        using var owner = fixture.Client(tenant, All);
        var created = (await (await owner.PostAsJsonAsync("/api/customers", new CustomerInput("Isolated"))).Content.ReadFromJsonAsync<CustomerResponse>())!;
        var audit = Assert.Single((await owner.GetFromJsonAsync<PagedResult<AuditResponse>>($"/api/audit?entityId={created.Id}"))!.Items);
        using var anonymous = fixture.Factory.CreateClient();
        foreach (var path in new[] { "/api/audit", "/api/audit/me", "/api/events" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        using var denied = fixture.Client(tenant, [CustomerPermissions.Read]);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.GetAsync("/api/audit?page=0")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.GetAsync("/api/events")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.PostAsync($"/api/events/{audit.Id}/retry", null)).StatusCode);
        using var forged = fixture.IdentityClient(Guid.NewGuid().ToString(), tenant,
            additionalClaims: [new Claim("permission", OperationsPermissions.AuditRead)]);
        Assert.Equal(HttpStatusCode.Forbidden, (await forged.GetAsync("/api/audit")).StatusCode);
        using var other = fixture.Client(Guid.NewGuid(), All);
        Assert.Empty((await other.GetFromJsonAsync<PagedResult<AuditResponse>>($"/api/audit?entityId={created.Id}"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/audit/{audit.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/events/{audit.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/events/{audit.Id}/retry", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync("/api/audit?pageSize=101")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync("/api/events?status=Invented")).StatusCode);
    }

    [Fact]
    public async Task Explicit_rollback_and_failed_fk_write_leave_no_phantom_audit_or_event()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        var customer = Customer.Create(tenant, "Rolled back");
        await using (var db = fixture.DbContext(tenant))
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            db.Customers.Add(customer);
            await db.SaveChangesAsync();
            await tx.RollbackAsync();
        }
        await AssertNoEvidence(customer.Id);
        var contact = Contact.Create(tenant, "Bad", "Reference", customerId: Guid.NewGuid());
        await using (var db = fixture.ContactsContext(tenant))
        {
            db.Contacts.Add(contact);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            // Retrying the same context after correcting input must not retain generated evidence.
            db.Entry(contact).State = EntityState.Detached;
            Assert.Empty(db.ChangeTracker.Entries<AuditEntry>());
            Assert.Empty(db.ChangeTracker.Entries<OutboxEvent>());
        }
        await AssertNoEvidence(contact.Id);
    }

    [Fact]
    public async Task Stale_contact_write_and_failed_tenant_spoof_do_not_create_evidence()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        var response = await client.PostAsJsonAsync("/api/contacts", new ContactInput("Ada", "Example"));
        var contact = (await response.Content.ReadFromJsonAsync<ContactResponse>())!;
        await using var first = fixture.ContactsContext(tenant);
        await using var stale = fixture.ContactsContext(tenant);
        var a = await first.Contacts.SingleAsync(e => e.Id == contact.Id);
        var b = await stale.Contacts.SingleAsync(e => e.Id == contact.Id);
        a.Update(1, "First", "Example", null, null, null, null, true, null);
        b.Update(1, "Stale", "Example", null, null, null, null, true, null);
        await first.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        await using var evidence = fixture.OperationsContext();
        Assert.Equal(2, await evidence.Audit.CountAsync(e => e.EntityId == contact.Id));
        var attacker = Guid.NewGuid();
        await using var spoof = fixture.DbContext(attacker);
        var foreign = Customer.Create(tenant, "Cross tenant");
        spoof.Customers.Add(foreign);
        await Assert.ThrowsAsync<InvalidOperationException>(() => spoof.SaveChangesAsync());
        await AssertNoEvidence(foreign.Id);
    }

    [Fact]
    public async Task Audit_evidence_cannot_be_updated_or_deleted_even_through_sql()
    {
        var entry = await AddSource();
        await using var db = fixture.OperationsContext();
        var tracked = await db.Audit.SingleAsync(e => e.Id == entry.Id);
        db.Audit.Remove(tracked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE audit.entries SET \"Operation\" = 'Forged' WHERE \"Id\" = {entry.Id}"));
        Assert.Equal("55000", error.SqlState);
        error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM audit.entries WHERE \"Id\" = {entry.Id}"));
        Assert.Equal("55000", error.SqlState);
    }

    [Fact]
    public async Task Relay_backoff_exhaustion_and_authorized_replay_preserve_event_identity()
    {
        await Drain(new RecordingPublisher());
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        await Drain(new RecordingPublisher());
        var entry = await AddSource(tenant);
        await Drain(new FailingPublisher(), maxAttempts: 2);
        await using (var db = fixture.OperationsContext())
        {
            var source = await db.Outbox.SingleAsync(e => e.EventId == entry.Id);
            Assert.Equal("Pending", source.State);
            Assert.Equal(1, source.Attempts);
            Assert.True(source.AvailableAt > DateTimeOffset.UtcNow);
            Assert.Equal("DeliveryHandoffFailed", source.LastError);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE messaging.outbox SET \"AvailableAt\" = {DateTimeOffset.UtcNow.AddMinutes(-1)} WHERE \"EventId\" = {entry.Id}");
        }
        await Drain(new FailingPublisher(), maxAttempts: 2);
        var failed = (await client.GetFromJsonAsync<EventResponse>($"/api/events/{entry.Id}"))!;
        Assert.Equal("Failed", failed.Status);
        Assert.Equal(2, failed.Attempts);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/events/{entry.Id}/retry", null)).StatusCode);
        var publisher = new RecordingPublisher();
        await Drain(publisher);
        Assert.Contains(entry.Id, publisher.Events);
        await using var verify = fixture.OperationsContext();
        Assert.Equal("Queued", (await verify.Outbox.SingleAsync(e => e.EventId == entry.Id)).State);
        Assert.Single(await verify.Audit.Where(e => e.EntityId == entry.Id && e.Operation == "Retried").ToArrayAsync());
    }

    [Fact]
    public async Task Concurrent_relays_skip_locked_rows_and_a_fresh_relay_recovers_pending_work()
    {
        await Drain(new RecordingPublisher());
        var entries = new List<AuditEntry>();
        for (var i = 0; i < 12; i++) entries.Add(await AddSource());
        var publisher = new RecordingPublisher();
        await Task.WhenAll(Drain(publisher), Drain(publisher), Drain(publisher));
        foreach (var entry in entries) Assert.Single(publisher.Events, id => id == entry.Id);
        var recovered = await AddSource();
        await Drain(publisher); // entirely new context and relay, no request/user scope
        Assert.Contains(recovered.Id, publisher.Events);
    }

    [Fact]
    public async Task Duplicate_and_concurrent_delivery_records_exactly_one_receipt_without_http_context()
    {
        var entry = await AddSource();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var scope = fixture.Factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync(new RecordedChange(entry.Id));
        }));
        await using var db = fixture.OperationsContext();
        Assert.Equal(1, await db.Receipts.CountAsync(e => e.EventId == entry.Id));
    }

    [Fact]
    public async Task Rabbit_outage_does_not_fail_business_commit_and_durable_delivery_recovers()
    {
        await Drain(new RecordingPublisher());
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        await Drain(new RecordingPublisher());
        Guid eventId;
        await fixture.StopRabbitAsync();
        try
        {
            var response = await client.PostAsJsonAsync("/api/customers", new CustomerInput("Committed during outage"));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var customer = (await response.Content.ReadFromJsonAsync<CustomerResponse>())!;
            await using var db = fixture.OperationsContext();
            eventId = (await db.Audit.SingleAsync(e => e.EntityId == customer.Id)).Id;
            using var scope = fixture.Factory.Services.CreateScope();
            var relay = scope.ServiceProvider.GetRequiredService<OutboxRelay>();
            while (await relay.DispatchOneAsync()) { }
            Assert.Equal("Queued", (await db.Outbox.AsNoTracking().SingleAsync(e => e.EventId == eventId)).State);
            Assert.False(await db.Receipts.AnyAsync(e => e.EventId == eventId));
            // The native outbox has accepted the handoff while the broker is offline.
            Assert.True(await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM wolverine.wolverine_outgoing_envelopes").SingleAsync() > 0);
        }
        finally { await fixture.StartRabbitAsync(); }
        await Eventually(async () =>
        {
            await using var db = fixture.OperationsContext();
            return await db.Receipts.AnyAsync(e => e.EventId == eventId);
        });
        var result = (await client.GetFromJsonAsync<EventResponse>($"/api/events/{eventId}"))!;
        Assert.Equal("Received", result.Status);
        Assert.NotNull(result.ReceivedAt);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/events/{eventId}/retry", null)).StatusCode);
    }

    [Fact]
    public async Task Unknown_broker_event_is_retried_then_retained_in_durable_error_storage()
    {
        var unknown = Guid.NewGuid();
        using (var scope = fixture.Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IMessageBus>().PublishAsync(new RecordedChange(unknown));
        var store = fixture.Factory.Services.GetRequiredService<IMessageStore>();
        await Eventually(async () =>
        {
            var errors = await store.DeadLetters.QueryAsync(new DeadLetterEnvelopeQuery
            {
                ExceptionMessage = "Unknown source event.", PageNumber = 1, PageSize = 10
            }, CancellationToken.None);
            return errors.TotalCount > 0;
        }, 65);
        await using var db = fixture.OperationsContext();
        Assert.False(await db.Receipts.AnyAsync(e => e.EventId == unknown));
    }

    private async Task<AuditEntry> AddSource(Guid? tenantId = null)
    {
        var entry = AuditEntry.Create(tenantId ?? Guid.NewGuid(), "tests.record", Guid.NewGuid(), "Created", ["Name"], AuditActor.System);
        await using var db = fixture.OperationsContext();
        db.Audit.Add(entry);
        db.Outbox.Add(OutboxEvent.Create(entry));
        await db.SaveChangesAsync();
        return entry;
    }
    private async Task AssertNoEvidence(Guid entityId)
    {
        await using var db = fixture.OperationsContext();
        Assert.False(await db.Audit.AnyAsync(e => e.EntityId == entityId));
        Assert.False(await (from e in db.Outbox join a in db.Audit on e.EventId equals a.Id where a.EntityId == entityId select e).AnyAsync());
    }
    private async Task Drain(IRecordedChangePublisher publisher, int maxAttempts = 10)
    {
        await using var db = fixture.OperationsContext();
        var relay = new OutboxRelay(db, publisher, Options.Create(new OutboxOptions { MaxAttempts = maxAttempts }));
        while (await relay.DispatchOneAsync()) { }
    }
    private static async Task Eventually(Func<Task<bool>> condition, int seconds = 50)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(250);
        }
        Assert.Fail("Durable delivery did not complete before timeout.");
    }
    private sealed class RecordingPublisher : IRecordedChangePublisher
    {
        public ConcurrentBag<Guid> Events { get; } = [];
        public ValueTask PublishAsync(RecordedChange message, CancellationToken ct)
        {
            Events.Add(message.EventId);
            return ValueTask.CompletedTask;
        }
    }
    private sealed class FailingPublisher : IRecordedChangePublisher
    {
        public ValueTask PublishAsync(RecordedChange message, CancellationToken ct) => throw new InvalidOperationException("secret must not be persisted");
    }
}

public sealed class AuditEventsFixture : ApiFixture
{
    public AuditEventsFixture() => EnableOutboxWorker = false;
}
