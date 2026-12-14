using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Integrations.Services;

internal readonly record struct DispatchPage(Guid LastVisited, bool EndOfPass);

// Explicit background infrastructure only. No production effect or hosted dispatcher is registered.
internal sealed class IntegrationJobDispatcher(IServiceScopeFactory scopes, TimeProvider clock)
{
    private sealed record Scope(Guid? TenantId) : ITenantContext;

    internal async Task<DispatchPage> DispatchAsync(Guid after, int limit, CancellationToken stopping = default)
    {
        stopping.ThrowIfCancellationRequested();
        Guid[] tenants;
        await using (var routing = scopes.CreateAsyncScope())
        {
            var services = routing.ServiceProvider;
            if (services.GetRequiredService<IHttpContextAccessor>().HttpContext is not null)
                throw new InvalidOperationException("Job dispatch requires a background context.");
            var options = services.GetRequiredService<DbContextOptions<IntegrationsDbContext>>();
            await using var reader = new IntegrationsDbContext(options, new Scope(null));
            tenants = await reader.ReadDueJobTenantsAsync(clock, after, limit, stopping);
        }

        var last = after;
        foreach (var id in tenants)
        {
            stopping.ThrowIfCancellationRequested();
            await using var visit = scopes.CreateAsyncScope();
            var services = visit.ServiceProvider;
            var tenant = new Scope(id);
            var options = services.GetRequiredService<DbContextOptions<IntegrationsDbContext>>();
            // Resolve required dependencies before taking a lease.
            var runner = new ProbeJobCompletion(options, tenant, clock,
                services.GetRequiredService<ILocalProbeEffect>(), services.GetRequiredService<IMembershipAccessReader>());
            var lease = await new IntegrationJobClaimer(options, tenant, clock).ClaimAsync(stopping);
            if (lease is not null)
                await runner.RunAttemptAsync(lease.JobId, lease.Token, stopping);
            last = id;
        }
        return new(last, tenants.Length < limit);
    }
}
