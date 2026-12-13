using Microsoft.EntityFrameworkCore;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Persistence.Operations;

namespace OpenNexus.Platform.Events;

public sealed class RecordedChangeHandler(OperationsDbContext db, IEnumerable<IRecordedChangeSubscriber> subscribers)
{
    public async Task Handle(RecordedChange message, CancellationToken ct)
    {
        var source = await db.Outbox.AsNoTracking().Where(e => e.EventId == message.EventId)
            .Join(db.Audit, e => e.EventId, a => a.Id, (e, a) => new RecordedChangeDetails(
                a.Id, a.TenantId, a.EntityType, a.EntityId, a.Operation, a.OccurredAt)).SingleOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Unknown source event.");
        // Each subscriber commits its own idempotent local effect before the operational receipt.
        foreach (var subscriber in subscribers) await subscriber.ReceiveAsync(source, ct);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO messaging.receipts ("EventId", "ReceivedAt")
            SELECT "EventId", {DateTimeOffset.UtcNow} FROM messaging.outbox WHERE "EventId" = {message.EventId}
            ON CONFLICT ("EventId") DO NOTHING
            """, ct);
        if (inserted == 0 && !await db.Outbox.AnyAsync(e => e.EventId == message.EventId, ct))
            throw new InvalidOperationException("Unknown source event.");
    }
}
