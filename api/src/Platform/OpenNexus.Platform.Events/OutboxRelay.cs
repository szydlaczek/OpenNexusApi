using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Persistence.Operations;
using Wolverine;

namespace OpenNexus.Platform.Events;

public sealed class OutboxOptions
{
    public int MaxAttempts { get; set; } = 10;
    public int PollIntervalMilliseconds { get; set; } = 1000;
}

public interface IRecordedChangePublisher
{
    ValueTask PublishAsync(RecordedChange message, CancellationToken ct);
}

public sealed class WolverineChangePublisher(IMessageBus bus) : IRecordedChangePublisher
{
    public async ValueTask PublishAsync(RecordedChange message, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // The configured destination MUST use Wolverine's durable outbox. Success
        // means persisted handoff, not broker/consumer completion.
        await bus.PublishAsync(message);
    }
}

public sealed class OutboxRelay(OperationsDbContext db, IRecordedChangePublisher publisher, IOptions<OutboxOptions> options)
{
    public async Task<bool> DispatchOneAsync(CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var records = await db.Outbox.FromSqlInterpolated($"""
            SELECT * FROM messaging.outbox
            WHERE "State" = 'Pending' AND "AvailableAt" <= {DateTimeOffset.UtcNow}
            ORDER BY "AvailableAt", "EventId" LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToArrayAsync(ct);
        var record = records.SingleOrDefault();
        if (record is null) return false;
        try
        {
            await publisher.PublishAsync(new RecordedChange(record.EventId), ct);
            record.Queued();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            record.Failed(options.Value.MaxAttempts);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return true;
    }
}
