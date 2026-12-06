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
using OpenNexus.Platform.Core.MultiTenancy;
using Testcontainers.PostgreSql;

namespace OpenNexusApi.Tests.Infrastructure;

public sealed class ApiFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer database = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private readonly byte[] signingKey = RandomNumberGenerator.GetBytes(64);
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public HttpStatusCode ReadinessBeforeMigrations { get; private set; }

    public async Task InitializeAsync()
    {
        await database.StartAsync();
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<CustomersDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<CustomersDbContext>>();
                services.AddDbContext<CustomersDbContext>(options => options.UseNpgsql(database.GetConnectionString(),
                    postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "customers")));
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true, ValidIssuer = "opennexus-tests",
                        ValidateAudience = true, ValidAudience = "opennexus-api-tests",
                        ValidateLifetime = true, ClockSkew = TimeSpan.Zero,
                        ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(signingKey)
                    };
                });
            });
        });

        using var probe = Factory.CreateClient();
        ReadinessBeforeMigrations = (await probe.GetAsync("/health/ready")).StatusCode;
        using var scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<CustomersDbContext>().Database.MigrateAsync();
    }

    public HttpClient Client(Guid? tenantId, IEnumerable<string>? permissions = null)
    {
        var claims = new List<Claim>();
        if (tenantId is { } id)
        {
            claims.Add(new Claim("tenant_id", id.ToString()));
        }
        claims.AddRange((permissions ?? CustomerPermissions.All).Select(permission => new Claim("permission", permission)));
        return ClientWithClaims(claims);
    }

    public HttpClient ClientWithClaims(IEnumerable<Claim> claims)
    {
        var token = new JwtSecurityToken("opennexus-tests", "opennexus-api-tests",
            claims.Append(new Claim("sub", "test-user")), expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(signingKey), SecurityAlgorithms.HmacSha256));
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        return client;
    }

    public CustomersDbContext DbContext(Guid tenantId) => new(
        new DbContextOptionsBuilder<CustomersDbContext>().UseNpgsql(database.GetConnectionString()).Options,
        new FixedTenantContext(tenantId));

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        await database.DisposeAsync();
    }

    private sealed record FixedTenantContext(Guid? TenantId) : ITenantContext;
}
