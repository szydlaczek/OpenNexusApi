using Microsoft.EntityFrameworkCore;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Persistence.Operations;

namespace OpenNexus.Platform.Events;

public sealed class RecordedChangeHandler(OperationsDbContext db)
{
    public async Task Handle(RecordedChange message, CancellationToken ct)
    {
        // Read canonical source data, never a tenant/payload supplied by a broker sender.
        // This receipt is the first idempotent subscriber. Future effects need their
        // own subscriber key and an atomic receipt + effect in that subscriber's store.
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO messaging.receipts ("EventId", "ReceivedAt")
            SELECT "EventId", {DateTimeOffset.UtcNow} FROM messaging.outbox WHERE "EventId" = {message.EventId}
            ON CONFLICT ("EventId") DO NOTHING
            """, ct);
        if (inserted == 0 && !await db.Outbox.AnyAsync(e => e.EventId == message.EventId, ct))
            throw new InvalidOperationException("Unknown source event.");
    }
}
