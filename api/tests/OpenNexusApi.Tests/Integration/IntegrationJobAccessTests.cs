using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Features;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;
using OpenNexus.Platform.Domain;
using OpenNexus.Platform.Security;
using OpenNexusApi.Tests.Infrastructure;
using Wolverine;

namespace OpenNexusApi.Tests.Integration;

public sealed class UserProbeFixture : ApiFixture
{
    internal ProbeLogs Logs { get; } = new();

    public UserProbeFixture() => ConfigureServices = services =>
    {
        services.AddPermissions([UserProbeAccess.Permission]);
        services.AddLogging(b => b.AddProvider(Logs).AddFilter<ProbeLogs>(null, LogLevel.Debug));
    };
}

public sealed partial class IntegrationJobAccessTests(UserProbeFixture fixture) : IClassFixture<UserProbeFixture>
{
    private sealed record Scope(Guid? TenantId) : ITenantContext;
    private readonly Guid tenant = Guid.NewGuid();
    private readonly EnqueueUserProbeCommand command = new(Guid.NewGuid());
    private DbContextOptions<IntegrationsDbContext> Options =>
        new DbContextOptionsBuilder<IntegrationsDbContext>().UseNpgsql(fixture.ConnectionString).Options;

    private Task<Guid> Enqueue(HttpClient client, EnqueueUserProbeCommand request) => Enqueue(fixture, client, request);

    internal static async Task<Guid> Enqueue(ApiFixture fixture, HttpClient client, EnqueueUserProbeCommand request)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Headers.Authorization = client.DefaultRequestHeaders.Authorization!.ToString();
        accessor.HttpContext = http;
        try
        {
            var result = await http.AuthenticateAsync("Bearer");
            Assert.True(result.Succeeded);
            http.User = result.Principal!;
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => services.GetRequiredService<IntegrationJobQueue>()
                .EnqueueAsync(new(request.Reference), "technical", DateTimeOffset.UtcNow));
            return await services.GetRequiredService<IMessageBus>().InvokeAsync<Guid>(request);
        }
        finally { accessor.HttpContext = previous; }
    }

    internal sealed class Effect(Func<Task>? during = null) : ILocalProbeEffect
    {
        public bool Called { get; private set; }
        public async Task ApplyAsync(IntegrationsDbContext db, Guid tenantId, ProbeJob payload, CancellationToken ct)
        {
            Called = true;
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO user_probe_effects VALUES ({tenantId})", ct);
            if (during is not null) await during();
        }
    }

    private async Task Revoke(string scenario)
    {
        await using var db = fixture.DirectoryContext(tenant);
        var member = await db.Memberships.Include(m => m.Roles).ThenInclude(a => a.Role).SingleAsync();
        var role = member.Roles.Single().Role;
        var actor = new DirectoryActor(tenant, false, [UserProbeAccess.Permission]);
        if (scenario == "permission") role.Update(role.Version, role.Name, [], actor);
        else if (scenario == "tenant")
        {
            var company = await db.Tenants.SingleAsync(t => t.Id == tenant);
            company.Update(company.Version, company.Name, false, true);
        }
        else member.ChangeAccess(member.Version, scenario != "membership", scenario == "roles" ? [] : [role], actor, false);
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData("allowed")]
    [InlineData("membership")]
    [InlineData("permission")]
    [InlineData("roles")]
    [InlineData("tenant")]
    [InlineData("missing-reader")]
    [InlineData("during-effect")]
    public async Task AC06_execution_uses_current_directory_access_without_an_http_principal(string scenario)
    {
        using var client = fixture.Client(tenant, [UserProbeAccess.Permission]);
        var id = await Enqueue(client, command);
        Assert.Equal(id, await Enqueue(client, command));
        await using var db = fixture.IntegrationsContext(tenant);
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS user_probe_effects (tenant_id uuid NOT NULL)");
        var scheduled = await db.Jobs.AsNoTracking().SingleAsync();
        Assert.Equal(IntegrationJob.UserProbeKind, scheduled.Kind);
        Assert.Equal(ApiFixture.Issuer, scheduled.ActorIssuer);
        Assert.False(string.IsNullOrWhiteSpace(scheduled.ActorSubject));
        var lease = Assert.IsType<JobLease>(await new IntegrationJobClaimer(Options, new Scope(tenant), TimeProvider.System)
            .ClaimAsync());
        using var scope = fixture.Factory.Services.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IMembershipAccessReader>();
        var effect = new Effect(scenario == "during-effect" ? () => Revoke("permission") : null);
        var foreign = Guid.NewGuid();
        using var other = fixture.Client(foreign, [UserProbeAccess.Permission]);
        var wrong = new ProbeJobCompletion(Options, new Scope(foreign), TimeProvider.System, effect, reader);
        Assert.Equal(AttemptOutcome.LeaseLost, await wrong.RunAttemptAsync(id, lease.Token));
        Assert.False(effect.Called);
        if (scenario is "membership" or "permission" or "roles" or "tenant") await Revoke(scenario);

        var runner = new ProbeJobCompletion(Options, new Scope(tenant), TimeProvider.System, effect,
            scenario == "missing-reader" ? null : reader);
        var allowed = scenario == "allowed";
        Assert.Equal(allowed ? AttemptOutcome.Succeeded : AttemptOutcome.Failed,
            await runner.RunAttemptAsync(id, lease.Token));
        Assert.Equal(allowed || scenario == "during-effect", effect.Called);
        Assert.Equal(allowed ? 1 : 0, await db.JobReceipts.CountAsync());
        Assert.Equal(allowed ? 1 : 0, await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM user_probe_effects WHERE tenant_id = {tenant}").SingleAsync());
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(allowed ? JobState.Succeeded : JobState.Failed, job.State);
        if (!allowed) Assert.Equal(JobFailure.Permanent, job.Failure);
    }

    [Fact]
    public async Task AC06_missing_identity_wrong_issuer_and_forged_claims_cannot_enqueue()
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await Assert.ThrowsAsync<AuthenticationRequiredException>(() => bus.InvokeAsync<Guid>(command));
        using var client = fixture.Client(tenant, ["customers.read"]);
        // The handler still requires its fixed grant even if an internal caller changes the inherited request metadata.
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() =>
            Enqueue(client, command with { Permission = "customers.read" }));
        await using var directory = fixture.DirectoryContext(tenant);
        var member = await directory.Memberships.Include(m => m.User).SingleAsync();
        using var forged = fixture.IdentityClient(member.User.Subject, tenant,
            additionalClaims: [new("permission", UserProbeAccess.Permission), new("role", "Owner")]);
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() => Enqueue(forged, new(Guid.Empty)));
        using var authorized = fixture.Client(tenant, [UserProbeAccess.Permission]);
        await Assert.ThrowsAsync<ValidationException>(() => Enqueue(authorized, new(Guid.Empty)));
        var subject = await directory.Memberships.Where(m => m.Id != member.Id).Select(m => m.User.Subject).SingleAsync();
        using var other = fixture.IdentityClient(subject, Guid.NewGuid());
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() => Enqueue(other, command));
        using var wrong = fixture.IdentityClient(subject, tenant, ApiFixture.OtherIssuer);
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() => Enqueue(wrong, command));
        await using var db = fixture.IntegrationsContext(tenant);
        Assert.Empty(await db.Jobs.ToArrayAsync());
    }

    [Fact]
    public async Task AC06_replay_cannot_replace_the_actor_or_share_a_technical_key()
    {
        using var first = fixture.Client(tenant, [UserProbeAccess.Permission]);
        using var second = fixture.Client(tenant, [UserProbeAccess.Permission]);
        var id = await Enqueue(first, command);
        await Assert.ThrowsAsync<DomainException>(() => Enqueue(second, command));
        await using var db = fixture.IntegrationsContext(tenant);
        var technical = await new IntegrationJobQueue(db).EnqueueAsync(new(command.Reference),
            command.Reference.ToString("N"), DateTimeOffset.UtcNow);
        Assert.NotEqual(id, technical);
        Assert.Equal(id, await Enqueue(first, command));
    }
}

// Use the normal host catalog here. An old role entry alone must never enable this test capability.
public sealed partial class IntegrationJobTests
{
    [Fact]
    public async Task AC06_unregistered_permission_and_incomplete_actor_fail_closed()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, [UserProbeAccess.Permission]);
        using var scope = fixture.Factory.Services.CreateScope();
        Assert.False(scope.ServiceProvider.GetRequiredService<PermissionCatalog>().Contains(UserProbeAccess.Permission));
        await using var directory = fixture.DirectoryContext(tenant);
        var identity = await directory.Memberships.Select(m => new { m.User.Issuer, m.User.Subject }).SingleAsync();
        await using var db = fixture.IntegrationsContext(tenant);
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS probe_effects (tenant_id uuid NOT NULL)");
        var job = IntegrationJob.ScheduleUserProbe(tenant, payload, identity.Issuer, identity.Subject, Due);
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        var lease = Assert.IsType<JobLease>(await Claim(tenant, Due));
        var runner = new ProbeJobCompletion(new DbContextOptionsBuilder<IntegrationsDbContext>()
            .UseNpgsql(fixture.ConnectionString).Options, new Scope(tenant), new Clock(Due),
            new ProbeEffect(payload.Reference), scope.ServiceProvider.GetRequiredService<IMembershipAccessReader>());
        Assert.Equal(AttemptOutcome.Failed, await runner.RunAttemptAsync(job.Id, lease.Token));
        Assert.Empty(await db.JobReceipts.ToArrayAsync());
        Assert.Equal(0, await EffectCount(db, tenant));
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE integrations.jobs SET "ActorSubject" = NULL WHERE "TenantId" = {tenant} AND "Id" = {job.Id}
                """));
        Assert.Equal("CK_jobs_actor", error.ConstraintName);
    }
}
