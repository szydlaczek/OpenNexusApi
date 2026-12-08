using System.Linq.Expressions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;
using OpenNexus.Platform.Domain;
using OpenNexus.Platform.Persistence.Operations;

namespace OpenNexusApi.Operations;

public static class OperationsPermissions
{
    public const string AuditRead = "audit.read";
    public const string EventsRead = "events.read";
    public const string EventsRetry = "events.retry";
    public static readonly string[] All = [AuditRead, EventsRead, EventsRetry];
}

public sealed record AuditResponse(Guid Id, Guid? TenantId, string EntityType, Guid EntityId, string Operation,
    DateTimeOffset OccurredAt, string? ActorIssuer, string? ActorSubject, string CorrelationId, string[] ChangedProperties)
{
    internal static readonly Expression<Func<AuditEntry, AuditResponse>> Projection = e => new(e.Id, e.TenantId,
        e.EntityType, e.EntityId, e.Operation, e.OccurredAt, e.ActorIssuer, e.ActorSubject, e.CorrelationId, e.ChangedProperties);
}
public sealed record EventResponse
{
    public Guid Id { get; init; }
    public string Status { get; init; } = null!;
    public string EntityType { get; init; } = null!;
    public Guid EntityId { get; init; }
    public string Operation { get; init; } = null!;
    public DateTimeOffset OccurredAt { get; init; }
    public int Attempts { get; init; }
    public DateTimeOffset AvailableAt { get; init; }
    public DateTimeOffset? QueuedAt { get; init; }
    public DateTimeOffset? ReceivedAt { get; init; }
    public string? LastError { get; init; }
}

public sealed record ListAuditQuery(int Page = 1, int PageSize = 20, string? EntityType = null, Guid? EntityId = null,
    string? Operation = null, DateTimeOffset? From = null, DateTimeOffset? To = null)
    : PermissionRequest<PagedResult<AuditResponse>>(OperationsPermissions.AuditRead), IPagedRequest;
public sealed record GetAuditQuery(Guid Id) : PermissionRequest<AuditResponse?>(OperationsPermissions.AuditRead);
public sealed record MyAuditQuery(int Page = 1, int PageSize = 20) : IdentityRequest<PagedResult<AuditResponse>>, IPagedRequest;
public sealed record ListEventsQuery(int Page = 1, int PageSize = 20, string? Status = null)
    : PermissionRequest<PagedResult<EventResponse>>(OperationsPermissions.EventsRead), IPagedRequest;
public sealed record GetEventQuery(Guid Id) : PermissionRequest<EventResponse?>(OperationsPermissions.EventsRead);
public sealed record RetryEventCommand(Guid Id) : PermissionRequest<bool>(OperationsPermissions.EventsRetry);

public sealed class ListAuditValidator : PagedRequestValidator<ListAuditQuery>
{
    public ListAuditValidator()
    {
        RuleFor(q => q.EntityType).MaximumLength(150);
        RuleFor(q => q.Operation).Must(v => v is null or "Created" or "Updated" or "Deleted" or "Retried");
        RuleFor(q => q.From).Must(v => v is null || v.Value.Offset == TimeSpan.Zero).WithMessage("Use UTC timestamps.");
        RuleFor(q => q.To).Must(v => v is null || v.Value.Offset == TimeSpan.Zero).WithMessage("Use UTC timestamps.");
        RuleFor(q => q).Must(q => q.From is null || q.To is null || q.From <= q.To).WithMessage("From must not exceed To.");
    }
}
public sealed class ListEventsValidator : PagedRequestValidator<ListEventsQuery>
{
    public ListEventsValidator() => RuleFor(q => q.Status).Must(v => v is null or "Pending" or "Queued" or "Received" or "Failed");
}

public sealed class ListAuditHandler(OperationsDbContext db, ITenantContext tenant)
{
    public async Task<PagedResult<AuditResponse>> Handle(ListAuditQuery q, CancellationToken ct)
    {
        var records = db.Audit.AsNoTracking().Where(e => e.TenantId == tenant.RequiredTenantId);
        if (q.EntityType is not null) records = records.Where(e => e.EntityType == q.EntityType);
        if (q.EntityId is not null) records = records.Where(e => e.EntityId == q.EntityId);
        if (q.Operation is not null) records = records.Where(e => e.Operation == q.Operation);
        if (q.From is not null) records = records.Where(e => e.OccurredAt >= q.From);
        if (q.To is not null) records = records.Where(e => e.OccurredAt <= q.To);
        return await AuditQueries.Page(records, q.Page, q.PageSize, ct);
    }
}
public sealed class GetAuditHandler(OperationsDbContext db, ITenantContext tenant)
{
    public Task<AuditResponse?> Handle(GetAuditQuery q, CancellationToken ct) => db.Audit.AsNoTracking()
        .Where(e => e.TenantId == tenant.RequiredTenantId && e.Id == q.Id).Select(AuditResponse.Projection).SingleOrDefaultAsync(ct);
}
public sealed class MyAuditHandler(OperationsDbContext db, ICurrentUser user)
{
    public Task<PagedResult<AuditResponse>> Handle(MyAuditQuery q, CancellationToken ct)
    {
        var identity = ExternalIdentity.From(user.Principal)!;
        return AuditQueries.Page(db.Audit.AsNoTracking().Where(e => e.TenantId == null &&
            e.ActorIssuer == identity.Issuer && e.ActorSubject == identity.Subject), q.Page, q.PageSize, ct);
    }
}
internal static class AuditQueries
{
    public static async Task<PagedResult<AuditResponse>> Page(IQueryable<AuditEntry> records, int page, int size, CancellationToken ct)
    {
        var total = await records.CountAsync(ct);
        var items = await records.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id)
            .Skip((page - 1) * size).Take(size).Select(AuditResponse.Projection).ToArrayAsync(ct);
        return new(items, page, size, total);
    }
}
internal static class EventQueries
{
    public static IQueryable<EventResponse> ForTenant(OperationsDbContext db, Guid tenantId) =>
        from source in db.Outbox.AsNoTracking()
        join audit in db.Audit on source.EventId equals audit.Id
        join receipt in db.Receipts on source.EventId equals receipt.EventId into receipts
        from receipt in receipts.DefaultIfEmpty()
        where audit.TenantId == tenantId
        select new EventResponse
        {
            Id = source.EventId, Status = receipt != null ? "Received" : source.State,
            EntityType = audit.EntityType, EntityId = audit.EntityId, Operation = audit.Operation,
            OccurredAt = audit.OccurredAt, Attempts = source.Attempts, AvailableAt = source.AvailableAt,
            QueuedAt = source.QueuedAt, ReceivedAt = receipt != null ? receipt.ReceivedAt : null, LastError = source.LastError
        };
}
public sealed class ListEventsHandler(OperationsDbContext db, ITenantContext tenant)
{
    public async Task<PagedResult<EventResponse>> Handle(ListEventsQuery q, CancellationToken ct)
    {
        var records = EventQueries.ForTenant(db, tenant.RequiredTenantId);
        if (q.Status is not null) records = records.Where(e => e.Status == q.Status);
        var total = await records.CountAsync(ct);
        var items = await records.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id)
            .Skip((q.Page - 1) * q.PageSize).Take(q.PageSize).ToArrayAsync(ct);
        return new(items, q.Page, q.PageSize, total);
    }
}
public sealed class GetEventHandler(OperationsDbContext db, ITenantContext tenant)
{
    public Task<EventResponse?> Handle(GetEventQuery q, CancellationToken ct) =>
        EventQueries.ForTenant(db, tenant.RequiredTenantId).SingleOrDefaultAsync(e => e.Id == q.Id, ct);
}
public sealed class RetryEventHandler(OperationsDbContext db, ITenantContext tenant, IAuditActor actor)
{
    public async Task<bool> Handle(RetryEventCommand q, CancellationToken ct)
    {
        var tenantId = tenant.RequiredTenantId;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // The signed tenant predicate applies before acquiring the delivery-state lock.
        var records = await db.Outbox.FromSqlInterpolated($"""
            SELECT o.* FROM messaging.outbox o JOIN audit.entries a ON a."Id" = o."EventId"
            WHERE o."EventId" = {q.Id} AND a."TenantId" = {tenantId} FOR UPDATE OF o
            """).ToArrayAsync(ct);
        var record = records.SingleOrDefault();
        if (record is null) return false;
        if (record.State == "Pending" || await db.Receipts.AnyAsync(e => e.EventId == q.Id, ct))
            throw new DomainException("event_not_replayable", "Only queued or failed events without a receipt can be retried.");
        record.Replay();
        db.Audit.Add(AuditEntry.Create(tenantId, "messaging.event", q.Id, "Retried", [], actor.Current));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
