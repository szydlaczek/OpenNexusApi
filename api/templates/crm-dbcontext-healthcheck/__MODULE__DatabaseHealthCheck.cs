using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace OpenNexus.Modules.__MODULE__.Persistence;

internal sealed class __MODULE__DatabaseHealthCheck(__MODULE__DbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!db.Database.GetMigrations().Any())
                return HealthCheckResult.Unhealthy("No compiled database migrations.");

            var connected = await db.Database.CanConnectAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!connected) return HealthCheckResult.Unhealthy("PostgreSQL is unavailable.");

            var pending = await db.Database.GetPendingMigrationsAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return pending.Any()
                ? HealthCheckResult.Unhealthy("Database migrations are pending.")
                : HealthCheckResult.Healthy();
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return HealthCheckResult.Unhealthy("Database health check failed.");
        }
    }
}
