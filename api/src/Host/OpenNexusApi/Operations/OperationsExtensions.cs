using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.Security;
using OpenNexus.Platform.Events;
using OpenNexus.Platform.Persistence.Operations;
using OpenNexus.Platform.Security;
using Wolverine;

namespace OpenNexusApi.Operations;

internal static class OperationsExtensions
{
    public static void AddOperations(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("Configure ConnectionStrings:Postgres."),
            pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "messaging")));
        services.AddScoped<IAuditActor, HttpAuditActor>();
        services.AddScoped<IRecordedChangePublisher, WolverineChangePublisher>();
        services.AddScoped<OutboxRelay>();
        services.AddOptions<OutboxOptions>().Bind(configuration.GetSection("Outbox"))
            .Validate(o => o.MaxAttempts is >= 1 and <= 100 && o.PollIntervalMilliseconds is >= 100 and <= 60000)
            .ValidateOnStart();
        services.AddHostedService<OutboxWorker>();
        services.AddScoped<IValidator<ListAuditQuery>, ListAuditValidator>();
        services.AddScoped<IValidator<MyAuditQuery>, PagedRequestValidator<MyAuditQuery>>();
        services.AddScoped<IValidator<ListEventsQuery>, ListEventsValidator>();
        services.AddPermissions(OperationsPermissions.All);
        services.AddHealthChecks().AddCheck<OperationsHealthCheck>("operations-postgres", tags: ["ready"]);
    }

    public static void MapOperations(this WebApplication app)
    {
        var audit = app.MapGroup("/api/audit").WithTags("Audit").RequireAuthorization(SecurityPolicies.AuthenticatedIdentity);
        audit.MapGet("/", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20,
            string? entityType = null, Guid? entityId = null, string? operation = null,
            DateTimeOffset? from = null, DateTimeOffset? to = null) => Results.Ok(await bus.InvokeAsync<PagedResult<AuditResponse>>(
                new ListAuditQuery(page, pageSize, entityType, entityId, operation, from, to), ct)));
        audit.MapGet("/me", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20) =>
            Results.Ok(await bus.InvokeAsync<PagedResult<AuditResponse>>(new MyAuditQuery(page, pageSize), ct)));
        audit.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<AuditResponse?>(new GetAuditQuery(id), ct) is { } result ? Results.Ok(result) : Results.NotFound());

        var events = app.MapGroup("/api/events").WithTags("Events").RequireAuthorization();
        events.MapGet("/", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20, string? status = null) =>
            Results.Ok(await bus.InvokeAsync<PagedResult<EventResponse>>(new ListEventsQuery(page, pageSize, status), ct)));
        events.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<EventResponse?>(new GetEventQuery(id), ct) is { } result ? Results.Ok(result) : Results.NotFound());
        events.MapPost("/{id:guid}/retry", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<bool>(new RetryEventCommand(id), ct) ? Results.NoContent() : Results.NotFound());
    }
}

internal sealed class OperationsHealthCheck(OperationsDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!await db.Database.CanConnectAsync(cancellationToken)) return HealthCheckResult.Unhealthy("PostgreSQL unavailable.");
        return (await db.Database.GetPendingMigrationsAsync(cancellationToken)).Any()
            ? HealthCheckResult.Unhealthy("Operations migrations pending.") : HealthCheckResult.Healthy();
    }
}
