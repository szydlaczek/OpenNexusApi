using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;
using Npgsql;
using OpenNexus.Modules.Integrations.Contracts;
using OpenNexus.Modules.Integrations.Persistence;

namespace OpenNexusApi.Tests.Integration;

public sealed partial class WebhookTests
{
    [Fact]
    public async Task Debug_logging_excludes_issued_and_rotated_secrets_and_protected_database_values()
    {
        var logs = new WebhookLogs();
        using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureLogging(
            logging => logging.SetMinimumLevel(LogLevel.Debug).AddProvider(logs)));
        var tenant = Guid.NewGuid(); using var seeded = fixture.Client(tenant, Admin);
        using var admin = factory.CreateClient(); admin.DefaultRequestHeaders.Authorization = seeded.DefaultRequestHeaders.Authorization;
        var issued = await Issue(admin);
        var rotated = await Read<IssuedWebhookResponse>(await admin.PostAsJsonAsync(Root + "/" + issued.Subscription.Id + "/rotate", new WebhookVersionInput(1)), HttpStatusCode.OK);
        var source = await Event(admin, tenant); await Receive(source); Assert.True(await Dispatch());
        await using var db = fixture.IntegrationsContext(tenant);
        var cipher = (await db.Subscriptions.SingleAsync()).ProtectedSecret;
        Assert.NotEmpty(logs.Messages);
        var text = string.Join("\n", logs.Messages);
        Assert.DoesNotContain(issued.Secret, text); Assert.DoesNotContain(rotated.Secret, text); Assert.DoesNotContain(cipher, text);
    }
    [Fact]
    public async Task Multiple_subscriptions_receive_one_delivery_each_and_another_tenant_receives_none()
    {
        var tenant = Guid.NewGuid(); using var admin = fixture.Client(tenant, Admin);
        var first = await Issue(admin); var second = await Issue(admin);
        var foreignTenant = Guid.NewGuid(); using var foreign = fixture.Client(foreignTenant, Admin);
        await Issue(foreign);
        var source = await Event(admin, tenant);
        await Task.WhenAll(Receive(source), Receive(source));
        Assert.Equal(source, (await Delivery(admin, first.Subscription.Id)).EventId);
        Assert.Equal(source, (await Delivery(admin, second.Subscription.Id)).EventId);
        await using (var other = fixture.IntegrationsContext(foreignTenant)) Assert.Empty(await other.Deliveries.ToArrayAsync());
        Assert.True(await Dispatch()); Assert.True(await Dispatch()); Assert.False(await Dispatch());
        Assert.Equal(2, fixture.Transport.Packets.Count(p => p.EventId == source));
    }
    [Fact]
    public async Task Additive_integrations_migration_and_rollback_preserve_populated_directory_and_business_data()
    {
        // A new GUID database in this fixture's disposable PostgreSQL only.
        var name = "int02_" + Guid.NewGuid().ToString("N");
        await using var connection = new NpgsqlConnection(fixture.ConnectionString); await connection.OpenAsync();
        await using (var create = new NpgsqlCommand("CREATE DATABASE \"" + name + "\"", connection))
            await create.ExecuteNonQueryAsync();
        try
        {
            var cs = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = name }.ConnectionString;
            await using var db = new IntegrationsDbContext(new DbContextOptionsBuilder<IntegrationsDbContext>()
                .UseNpgsql(cs, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "integrations")).Options, new WebhookTenantScope(null));
            await using (var operations = new OpenNexus.Platform.Persistence.Operations.OperationsDbContext(
                new DbContextOptionsBuilder<OpenNexus.Platform.Persistence.Operations.OperationsDbContext>().UseNpgsql(cs,
                    pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "messaging")).Options))
                await operations.Database.MigrateAsync();
            var tenant = Guid.NewGuid();
            await using (var directory = new OpenNexus.Modules.Directory.Persistence.DirectoryDbContext(
                new DbContextOptionsBuilder<OpenNexus.Modules.Directory.Persistence.DirectoryDbContext>().UseNpgsql(cs,
                    pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "directory")).Options, new WebhookTenantScope(tenant)))
            {
                await directory.Database.MigrateAsync();
                directory.Tenants.Add(OpenNexus.Modules.Directory.Domain.Tenant.Create("Preserved tenant", tenant));
                var actor = new OpenNexus.Modules.Directory.Domain.DirectoryActor(tenant, false, ["customers.read"]);
                var role = OpenNexus.Modules.Directory.Domain.Role.Create(tenant, "Preserved role", ["customers.read"], actor);
                directory.Memberships.Add(OpenNexus.Modules.Directory.Domain.Membership.Create(tenant,
                    OpenNexus.Modules.Directory.Domain.UserProfile.Create(new("legacy", "existing"), "Preserved profile"), [role], actor));
                await directory.SaveChangesAsync();
            }
            await using (var customers = new OpenNexus.Modules.Customers.Persistence.CustomersDbContext(
                new DbContextOptionsBuilder<OpenNexus.Modules.Customers.Persistence.CustomersDbContext>().UseNpgsql(cs,
                    pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "customers")).Options, new WebhookTenantScope(tenant)))
            {
                await customers.Database.MigrateAsync();
                customers.Customers.Add(OpenNexus.Modules.Customers.Domain.Customer.Create(tenant, "Preserved customer", "preserved@example.test"));
                await customers.SaveChangesAsync();
            }
            var before = await Snapshot(db);
            await db.Database.MigrateAsync();
            Assert.Equal(before, await Snapshot(db));
            // Roll this feature alone back and forward in an already populated CRM database.
            await db.GetService<IMigrator>().MigrateAsync("0");
            Assert.Equal(before, await Snapshot(db));
            await db.Database.MigrateAsync();
            Assert.Equal(before, await Snapshot(db));
        }
        finally
        {
            await using var drop = new NpgsqlCommand("DROP DATABASE \"" + name + "\" WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }
    private static async Task<string> Snapshot(IntegrationsDbContext db)
    {
        var cs = db.Database.GetConnectionString();
        await using var connection = new NpgsqlConnection(cs); await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT (SELECT md5(coalesce(jsonb_agg(to_jsonb(t) ORDER BY "Id")::text,'[]')) FROM directory.tenants t) || ':' ||
                   (SELECT md5(coalesce(jsonb_agg(to_jsonb(m) ORDER BY "Id")::text,'[]')) FROM directory.memberships m) || ':' ||
                   (SELECT md5(coalesce(jsonb_agg(to_jsonb(c) ORDER BY "Id")::text,'[]')) FROM customers.customers c) || ':' ||
                   (SELECT md5(coalesce(jsonb_agg(to_jsonb(a) ORDER BY "Id")::text,'[]')) FROM audit.entries a)
            """, connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }
    private sealed class WebhookLogs : ILoggerProvider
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
