using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenNexus.Modules.Contacts.Permissions;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Integrations.Contracts;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Features;
using OpenNexus.Modules.Integrations.Permissions;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using Wolverine;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class WebhookTests
{
    [Fact]
    public async Task Http_and_direct_wolverine_require_human_current_grants_before_validation()
    {
        using var anonymous = fixture.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Root)).StatusCode);
        var tenant = Guid.NewGuid(); using var denied = fixture.Client(tenant, [CustomerPermissions.Read]);
        var invalid = new CreateWebhookInput("", "http://localhost", []);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.PostAsJsonAsync(Root, invalid)).StatusCode);
        using var admin = fixture.Client(tenant, Admin);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(Root, invalid)).StatusCode);
        await Authenticated(admin, "Bearer", async bus =>
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<IssuedWebhookResponse>(new CreateWebhookCommand(invalid))));
        await Authenticated(denied, "Bearer", async bus =>
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<IssuedWebhookResponse>(new CreateWebhookCommand(invalid))));
        using (var scope = fixture.Factory.Services.CreateScope())
            await Assert.ThrowsAsync<AuthenticationRequiredException>(() => scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync<IssuedWebhookResponse>(new CreateWebhookCommand(invalid)));
        var key = await Read<IssuedApiKeyResponse>(await admin.PostAsJsonAsync("/api/api-keys",
            new CreateApiKeyInput("Machine", [CustomerPermissions.Read], fixture.Clock.GetUtcNow().AddHours(1))), HttpStatusCode.Created);
        using var machine = fixture.Factory.CreateClient();
        machine.DefaultRequestHeaders.Authorization = new("ApiKey", key.Credential);
        foreach (var route in new[] { Root, Root + "/event-types", Root + "/deliveries" })
            Assert.Equal(HttpStatusCode.Forbidden, (await machine.GetAsync(route)).StatusCode);
        await Authenticated(machine, "ApiKey", async bus =>
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<IssuedWebhookResponse>(new CreateWebhookCommand(invalid))));
    }
    [Fact]
    public async Task Catalog_and_old_and_requested_selections_are_bounded_by_current_actor_grants()
    {
        var tenant = Guid.NewGuid(); using var strong = fixture.Client(tenant, Admin.Concat([ContactPermissions.Read]));
        var issued = await Read<IssuedWebhookResponse>(await strong.PostAsJsonAsync(Root,
            new CreateWebhookInput("Strong", Url, ["customers.customer", "contacts.contact"])), HttpStatusCode.Created);
        using var limited = fixture.Client(tenant, WebhookPermissions.All.Concat([CustomerPermissions.Read]));
        var catalog = (await limited.GetFromJsonAsync<WebhookEventTypeResponse[]>(Root + "/event-types"))!;
        Assert.Equal("customers.customer", Assert.Single(catalog).EntityType);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.PostAsJsonAsync(Root,
            new CreateWebhookInput("Escalation", Url, ["contacts.contact"]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.PutAsJsonAsync(Root + "/" + issued.Subscription.Id,
            new UpdateWebhookInput("Strip stronger scope", Url, Entities, true, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.PostAsJsonAsync(Root + "/" + issued.Subscription.Id + "/rotate", new WebhookVersionInput(1))).StatusCode);
        await using var db = fixture.IntegrationsContext(tenant);
        Assert.Equal(1, (await db.Subscriptions.SingleAsync()).Version);
    }
    [Theory]
    [InlineData("unknown")]
    [InlineData("duplicate")]
    [InlineData("null")]
    [InlineData("url")]
    public async Task Invalid_requests_do_not_create_subscriptions_or_evidence(string invalid)
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var input = new CreateWebhookInput("ERP", invalid == "url" ? "https://receiver.example?secret=hidden" : Url,
            invalid == "unknown" ? ["directory.apikey"] : invalid == "duplicate" ? ["customers.customer", "customers.customer"] : invalid == "null" ? null! : Entities);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(Root, input)).StatusCode);
        await using var db = fixture.IntegrationsContext(tenant);
        Assert.Empty(await db.Subscriptions.ToArrayAsync());
        await using var ops = fixture.OperationsContext();
        Assert.Empty(await ops.Audit.Where(a => a.TenantId == tenant && a.EntityType.StartsWith("integrations.")).ToArrayAsync());
    }
    [Fact]
    public async Task Foreign_tenants_and_server_owned_input_fields_cannot_redirect_ownership_or_replay()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        using var owner = fixture.Client(a, Admin); using var other = fixture.Client(b, Admin);
        var issued = await Read<IssuedWebhookResponse>(await owner.PostAsJsonAsync(Root, new
        {
            name = "Owned", url = Url, entityTypes = Entities, tenantId = b, sponsorIssuer = "forged", sponsorSubject = "forged",
            secret = "attacker", protectedSecret = "attacker", version = 999
        }), HttpStatusCode.Created);
        Assert.NotEqual("forged", issued.Subscription.SponsorSubject); Assert.Equal(1, issued.Subscription.Version);
        var id = issued.Subscription.Id;
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(Root + "/" + id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(Root + "/" + id, new UpdateWebhookInput("Foreign", Url, Entities, false, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(Root + "/" + id + "/rotate", new WebhookVersionInput(1))).StatusCode);
        var eventId = await Event(owner, a); await Receive(eventId);
        var delivery = await Delivery(owner, id);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(Root + "/deliveries/" + delivery.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(Root + "/deliveries/" + delivery.Id + "/retry", new WebhookVersionInput(1))).StatusCode);
        Assert.Empty((await other.GetFromJsonAsync<PagedResult<WebhookDeliveryResponse>>(Root + "/deliveries"))!.Items);
        Assert.Empty((await other.GetFromJsonAsync<PagedResult<WebhookResponse>>(Root))!.Items);
        Assert.True(await Dispatch());
        Assert.Equal(1, fixture.Transport.Packets.Count(p => p.EventId == eventId));
    }
    [Fact]
    public async Task Concurrent_rotations_have_one_winner_and_one_new_secret_without_extra_evidence()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(admin);
        var path = Root + "/" + issued.Subscription.Id + "/rotate";
        var results = await Task.WhenAll(admin.PostAsJsonAsync(path, new WebhookVersionInput(1)), admin.PostAsJsonAsync(path, new WebhookVersionInput(1)));
        var winner = await Read<IssuedWebhookResponse>(Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK), HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.NotEqual(issued.Secret, winner.Secret); Assert.Equal(2, winner.Subscription.Version);
        await using var db = fixture.OperationsContext();
        Assert.Equal(2, await db.Audit.CountAsync(a => a.EntityId == issued.Subscription.Id));
    }
    [Fact]
    public async Task Composite_fks_and_detached_writes_protect_tenant_and_canonical_source_boundaries()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        using var owner = fixture.Client(a, Admin); using var other = fixture.Client(b, Admin);
        var issued = await Issue(owner); var foreign = await Issue(other);
        var foreignEvent = await Event(other, b);
        await using (var db = fixture.IntegrationsContext(a))
        {
            db.Deliveries.Add(WebhookDelivery.Create(a, issued.Subscription.Id, foreignEvent, Entities[0], "{}", fixture.Clock.GetUtcNow()));
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal("23503", Assert.IsType<PostgresException>(error.InnerException).SqlState);
        }
        foreach (var delete in new[] { false, true })
        {
            await using var db = fixture.IntegrationsContext(b);
            var forged = WebhookSubscription.Create(b, issued.Subscription.Id, "Forged", Url, Entities, "x", "y", "cipher", DateTimeOffset.UtcNow, Entities);
            if (delete) db.Remove(forged); else db.Update(forged);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        }
        var ownEvent = await Event(owner, a);
        await using (var db = fixture.IntegrationsContext(a))
        {
            db.Deliveries.Add(WebhookDelivery.Create(a, foreign.Subscription.Id, ownEvent, Entities[0], "{}", fixture.Clock.GetUtcNow()));
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal("23503", Assert.IsType<PostgresException>(error.InnerException).SqlState);
        }
        await using var verify = fixture.OperationsContext();
        Assert.Equal(1, await verify.Audit.CountAsync(audit => audit.EntityId == issued.Subscription.Id));
    }
    private async Task Authenticated(HttpClient token, string scheme, Func<IMessageBus, Task> action)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>(); var previous = accessor.HttpContext;
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers.Authorization = token.DefaultRequestHeaders.Authorization!.ToString(); accessor.HttpContext = context;
        try
        {
            var result = await context.AuthenticateAsync(scheme); Assert.True(result.Succeeded); context.User = result.Principal!;
            await action(scope.ServiceProvider.GetRequiredService<IMessageBus>());
        }
        finally { accessor.HttpContext = previous; }
    }
}
