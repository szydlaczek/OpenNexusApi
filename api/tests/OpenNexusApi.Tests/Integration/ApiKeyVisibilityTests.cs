using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexus.Platform.Core.Security;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class ApiKeyTests
{
    [Fact]
    public async Task Key_scopes_redact_fields_preserve_protected_values_and_block_filter_inference()
    {
        using var admin = fixture.Client(Guid.NewGuid(), Admin.Concat(MetadataPermissions.All));
        foreach (var key in new[] { "secret", "read_only" })
            await Read<FieldDefinitionResponse>(await admin.PostAsJsonAsync("/api/custom-field-definitions",
                new CreateFieldInput("customers.customer", key, "Text",
                    new(key, ReadPermission: key == "secret" ? CustomerPermissions.Delete : null,
                        WritePermission: CustomerPermissions.Delete))), HttpStatusCode.Created);
        using var json = JsonDocument.Parse("""{"secret":"hidden","read_only":"protected"}""");
        var customer = await Read<CustomerResponse>(await admin.PostAsJsonAsync("/api/customers",
            new CustomerInput("Private", CustomFields: json.RootElement.Clone())), HttpStatusCode.Created);
        var issued = await Issue(admin, CustomerPermissions.Read, CustomerPermissions.Update);
        using var machine = Machine(issued.Credential);
        var metadata = (await machine.GetFromJsonAsync<EntityMetadataResponse>("/api/metadata/entities/customers.customer"))!;
        Assert.DoesNotContain(metadata.CustomFields, f => f.Key == "secret");
        Assert.False(Assert.Single(metadata.CustomFields).CanWrite);
        var path = "/api/customers/" + customer.Id;
        var read = (await machine.GetFromJsonAsync<CustomerResponse>(path))!;
        Assert.False(read.CustomFields.TryGetProperty("secret", out _));
        var updated = await Read<CustomerResponse>(await machine.PutAsJsonAsync(path,
            new UpdateCustomerInput("Renamed", ExpectedVersion: 1)), HttpStatusCode.OK);
        Assert.False(updated.CustomFields.TryGetProperty("secret", out _));
        var stored = (await admin.GetFromJsonAsync<CustomerResponse>(path))!;
        Assert.Equal("hidden", stored.CustomFields.GetProperty("secret").GetString());
        Assert.Equal("protected", stored.CustomFields.GetProperty("read_only").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.GetAsync(
            "/api/customers?customField=secret&customValue=" + Uri.EscapeDataString("\"hidden\""))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.PutAsJsonAsync(path,
            new UpdateCustomerInput("Denied", CustomFields: json.RootElement.Clone(), ExpectedVersion: 2))).StatusCode);
        await Evidence(customer.Id, 2);
    }

    [Fact]
    public async Task Owner_sponsorship_does_not_make_a_machine_owner_or_expand_configured_grants()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var issued = await Issue(admin, CustomerPermissions.Read);
        await using (var db = fixture.DirectoryContext(tenant))
        {
            var member = await db.Memberships.Include(m => m.Roles).ThenInclude(a => a.Role)
                .SingleAsync(m => m.Id == issued.Key.SponsorMembershipId);
            var owner = Role.CreateOwner(tenant); db.Roles.Add(owner);
            var previous = member.Roles.ToArray();
            member.ChangeAccess(member.Version, true, [owner], new DirectoryActor(tenant, true, Admin), true);
            db.MembershipRoles.RemoveRange(previous);
            db.MembershipRoles.AddRange(member.Roles);
            await db.SaveChangesAsync();
        }
        using var machine = Machine(issued.Credential);
        await Authenticated(machine, "ApiKey", async (_, services, principal) =>
        {
            var access = await services.GetRequiredService<IUserAccessService>().GetAccessAsync(principal, tenant, default);
            Assert.True(access.IsActive); Assert.False(access.IsOwner);
            Assert.Equal(CustomerPermissions.Read, Assert.Single(access.Permissions));
        });
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.PostAsJsonAsync("/api/customers", new CustomerInput("Denied"))).StatusCode);
    }

    [Fact]
    public async Task Creation_authentication_and_errors_never_log_the_credential_or_digest()
    {
        var logs = new CapturedLogs();
        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Debug).AddProvider(logs)));
        using var seeded = fixture.Client(Guid.NewGuid(), Admin);
        using var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Authorization = seeded.DefaultRequestHeaders.Authorization;
        var issued = await Issue(admin, CustomerPermissions.Read);
        using var machine = factory.CreateClient();
        machine.DefaultRequestHeaders.Authorization = new("ApiKey", issued.Credential);
        Assert.Equal(HttpStatusCode.OK, (await machine.GetAsync("/api/customers")).StatusCode);
        var wrong = issued.Credential[..37] + new string('A', 43);
        machine.DefaultRequestHeaders.Authorization = new("ApiKey", wrong);
        Assert.Equal(HttpStatusCode.Unauthorized, (await machine.GetAsync("/api/customers")).StatusCode);
        Assert.NotEmpty(logs.Messages);
        var text = string.Join("\n", logs.Messages);
        Assert.DoesNotContain(issued.Credential, text);
        Assert.DoesNotContain(wrong, text);
        Assert.DoesNotContain(OpenNexus.Modules.Directory.Services.ApiKeyCredentials.Hash(issued.Credential), text);
        await Evidence(issued.Key.Id, 1);
    }

    private sealed class CapturedLogs : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Sink(Messages);
        public void Dispose() { }
        private sealed class Sink(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception));
        }
    }
}
