using Microsoft.EntityFrameworkCore;

namespace OpenNexus.Platform.Persistence;

public static class EntitySchemaLocks
{
    // Both contexts use the same PostgreSQL transaction lock namespace. No module table access is shared.
    public static Task AcquireAsync(DbContext db, Guid tenantId, string entityType, bool exclusive,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Schema locks require a transaction.");
        var key = $"opennexus:custom-fields:{tenantId:D}:{entityType}";
        return exclusive
            ? db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken)
            : db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({key}, 0))", cancellationToken);
    }
}
