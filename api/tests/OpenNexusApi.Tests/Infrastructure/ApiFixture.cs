using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Modules.Sales.Persistence;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Configuration;
using OpenNexus.Platform.Persistence.Operations;
using Microsoft.Extensions.Hosting;
using OpenNexusApi.Operations;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Modules.Metadata.Persistence;
using OpenNexus.Modules.Contacts.Persistence;
using OpenNexus.Modules.Activities.Persistence;
using OpenNexus.Platform.Core.MultiTenancy;
using Testcontainers.PostgreSql;

namespace OpenNexusApi.Tests.Infrastructure;

public class ApiFixture : IAsyncLifetime
{
    public const string Issuer = "opennexus-tests";
    public const string OtherIssuer = "opennexus-tests-other";
    public const string ProvisioningSubject = "provisioning-admin";
    private readonly PostgreSqlContainer database;
    public ApiFixture() : this(new PostgreSqlBuilder("postgres:17-alpine")) { }
    protected ApiFixture(PostgreSqlBuilder builder) => database = builder.Build();

    private readonly IContainer rabbit = new ContainerBuilder("rabbitmq:4-management-alpine")
        .WithPortBinding(5672, true).WithEnvironment("RABBITMQ_DEFAULT_USER", "opennexus")
        .WithEnvironment("RABBITMQ_DEFAULT_PASS", "test-only-password")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(5672)).Build();
    public string ConnectionString => database.GetConnectionString();
    public bool EnableOutboxWorker { get; init; } = true;
    public bool EnableWebhookWorker { get; init; }
    public Action<IServiceCollection>? ConfigureServices { get; init; }
    public TimeProvider CredentialTime { get; init; } = TimeProvider.System;
    public string RabbitConnectionString => $"amqp://opennexus:test-only-password@{rabbit.Hostname}:{rabbit.GetMappedPublicPort(5672)}/";
    private readonly byte[] signingKey = RandomNumberGenerator.GetBytes(64);
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public HttpStatusCode ReadinessBeforeMigrations { get; private set; }

    public async Task InitializeAsync()
    {
        await Task.WhenAll(database.StartAsync(), rabbit.StartAsync());
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = ConnectionString,
                ["ConnectionStrings:RabbitMq"] = RabbitConnectionString,
                ["LocalInfrastructure:Enabled"] = "false"
            }));
            builder.ConfigureTestServices(services =>
            {
                if (!EnableWebhookWorker)
                    foreach (var registration in services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(WebhookWorker)).ToArray())
                        services.Remove(registration);
                services.RemoveAll<DbContextOptions<IntegrationsDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<IntegrationsDbContext>>();
                services.AddDbContext<IntegrationsDbContext>(options => options.UseNpgsql(ConnectionString,
                    pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "integrations")));
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(CredentialTime);
                if (!EnableOutboxWorker)
                    foreach (var registration in services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(OutboxWorker)).ToArray())
                        services.Remove(registration);
                services.RemoveAll<DbContextOptions<OperationsDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<OperationsDbContext>>();
                services.AddDbContext<OperationsDbContext>(options => options.UseNpgsql(ConnectionString,
                    postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "messaging")));
                services.RemoveAll<DbContextOptions<CustomersDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<CustomersDbContext>>();
                services.AddDbContext<CustomersDbContext>(options => options.UseNpgsql(database.GetConnectionString(),
                    postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "customers")));
                services.RemoveAll<DbContextOptions<DirectoryDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<DirectoryDbContext>>();
                services.AddDbContext<DirectoryDbContext>(options => options.UseNpgsql(database.GetConnectionString(),
                    postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "directory")));
                services.RemoveAll<DbContextOptions<MetadataDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<MetadataDbContext>>();
                services.AddDbContext<MetadataDbContext>(options => options.UseNpgsql(database.GetConnectionString(),
                    postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "metadata")));
                services.RemoveAll<DbContextOptions<ContactsDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<ContactsDbContext>>();
                services.AddDbContext<ContactsDbContext>(options => options.UseNpgsql(database.GetConnectionString(),
                    postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "contacts")));
                services.RemoveAll<DbContextOptions<ActivitiesDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<ActivitiesDbContext>>();
                services.AddDbContext<ActivitiesDbContext>(options => options.UseNpgsql(database.GetConnectionString(),
                    postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "activities")));
                services.RemoveAll<DbContextOptions<SalesDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<SalesDbContext>>();
                services.AddDbContext<SalesDbContext>(options => options.UseNpgsql(ConnectionString,
                    postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "sales")));
                services.PostConfigure<ProvisioningOptions>(options => options.ProvisioningAdministrators =
                    [new ProvisioningIdentity(Issuer, ProvisioningSubject)]);
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true, ValidIssuers = [Issuer, OtherIssuer],
                        ValidateAudience = true, ValidAudience = "opennexus-api-tests",
                        ValidateLifetime = true, ClockSkew = TimeSpan.Zero,
                        ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(signingKey)
                    };
                });
                ConfigureServices?.Invoke(services);
            });
        });

        using var probe = Factory.CreateClient();
        ReadinessBeforeMigrations = (await probe.GetAsync("/health/ready")).StatusCode;
        using var scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<OperationsDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<DirectoryDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<CustomersDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<MetadataDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<ContactsDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<ActivitiesDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<SalesDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IntegrationsDbContext>().Database.MigrateAsync();
    }

    public HttpClient Client(Guid? tenantId, IEnumerable<string>? permissions = null)
    {
        var subject = Guid.NewGuid().ToString();
        if (tenantId is { } tenant && tenant != Guid.Empty)
        {
            using var db = DirectoryContext(tenant);
            if (!db.Tenants.Any(entity => entity.Id == tenant)) db.Tenants.Add(Tenant.Create("Test tenant", tenant));
            var profile = UserProfile.Create(new UserIdentity(Issuer, subject), "Test user");
            var actor = new DirectoryActor(tenant, false, permissions ?? CustomerPermissions.All);
            var role = Role.Create(tenant, "Role " + subject, permissions ?? CustomerPermissions.All, actor);
            db.Roles.Add(role);
            db.Memberships.Add(Membership.Create(tenant, profile, [role], actor));
            db.SaveChanges();
        }
        var claims = new List<Claim>();
        if (tenantId is { } id)
        {
            claims.Add(new Claim("tenant_id", id.ToString()));
        }
        claims.AddRange((permissions ?? CustomerPermissions.All).Select(permission => new Claim("permission", permission)));
        claims.Add(new Claim("sub", subject));
        return TokenClient(claims);
    }

    public HttpClient ClientWithClaims(IEnumerable<Claim> claims)
    {
        return TokenClient(claims.Append(new Claim("sub", "test-user")));
    }

    public HttpClient IdentityClient(string subject, Guid? tenantId = null, string issuer = Issuer,
        IEnumerable<Claim>? additionalClaims = null)
    {
        var claims = new List<Claim> { new("sub", subject) };
        if (tenantId is { } id) claims.Add(new Claim("tenant_id", id.ToString()));
        if (additionalClaims is not null) claims.AddRange(additionalClaims);
        return TokenClient(claims, issuer);
    }

    public HttpClient TokenClient(IEnumerable<Claim> claims, string issuer = Issuer)
    {
        var token = new JwtSecurityToken(issuer, "opennexus-api-tests",
            claims, expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(signingKey), SecurityAlgorithms.HmacSha256));
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        return client;
    }

    public IntegrationsDbContext IntegrationsContext(Guid tenantId) => new(
        new DbContextOptionsBuilder<IntegrationsDbContext>().UseNpgsql(ConnectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "integrations")).Options,
        new FixedTenantContext(tenantId));

    public CustomersDbContext DbContext(Guid tenantId) => new(
        new DbContextOptionsBuilder<CustomersDbContext>().UseNpgsql(database.GetConnectionString()).Options,
        new FixedTenantContext(tenantId));

    public DirectoryDbContext DirectoryContext(Guid? tenantId) => new(
        new DbContextOptionsBuilder<DirectoryDbContext>().UseNpgsql(database.GetConnectionString(),
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "directory")).Options,
        new FixedTenantContext(tenantId));

    public MetadataDbContext MetadataContext(Guid tenantId) => new(
        new DbContextOptionsBuilder<MetadataDbContext>().UseNpgsql(database.GetConnectionString(),
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "metadata")).Options,
        new FixedTenantContext(tenantId));

    public ContactsDbContext ContactsContext(Guid tenantId) => new(
        new DbContextOptionsBuilder<ContactsDbContext>().UseNpgsql(database.GetConnectionString(),
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "contacts")).Options, new FixedTenantContext(tenantId));

    public ActivitiesDbContext ActivitiesContext(Guid tenantId) => new(
        new DbContextOptionsBuilder<ActivitiesDbContext>().UseNpgsql(database.GetConnectionString(),
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "activities")).Options, new FixedTenantContext(tenantId));

    public SalesDbContext SalesContext(Guid tenantId) => new(new DbContextOptionsBuilder<SalesDbContext>()
        .UseNpgsql(ConnectionString, postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "sales")).Options,
        new FixedTenantContext(tenantId));

    public OperationsDbContext OperationsContext() => new(new DbContextOptionsBuilder<OperationsDbContext>()
        .UseNpgsql(ConnectionString, postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "messaging")).Options);

    public async Task StopRabbitAsync()
    {
        var result = await rabbit.ExecAsync(["rabbitmqctl", "stop_app"]);
        if (result.ExitCode != 0) throw new InvalidOperationException("Cannot stop test RabbitMQ application.");
    }
    public async Task StartRabbitAsync()
    {
        var result = await rabbit.ExecAsync(["rabbitmqctl", "start_app"]);
        if (result.ExitCode != 0) throw new InvalidOperationException("Cannot restart test RabbitMQ application.");
    }

    public async Task DisposeAsync()
    {
        if (Factory is not null) await Factory.DisposeAsync();
        await rabbit.DisposeAsync();
        await database.DisposeAsync();
    }

    private sealed record FixedTenantContext(Guid? TenantId) : ITenantContext;
}
