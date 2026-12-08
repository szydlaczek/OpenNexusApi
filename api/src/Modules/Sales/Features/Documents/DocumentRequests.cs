using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Sales.Contracts;
using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Modules.Sales.Permissions;
using OpenNexus.Modules.Sales.Persistence;
using OpenNexus.Modules.Sales.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Domain;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Sales.Features.Documents;

public sealed record CreateDocumentCommand(DocumentKind Kind, DocumentInput Input)
    : PermissionRequest<DocumentResponse>(SalesPermissions.Document(Kind, "create")), IHasInput<DocumentInput>;
public sealed record UpdateDocumentCommand(DocumentKind Kind, Guid Id, UpdateDocumentInput Input)
    : PermissionRequest<DocumentResponse?>(SalesPermissions.Document(Kind, "update")), IHasInput<UpdateDocumentInput>;
public sealed record DocumentStatusCommand(DocumentKind Kind, Guid Id, StatusInput Input)
    : PermissionRequest<DocumentResponse?>(SalesPermissions.Document(Kind, "update")), IHasInput<StatusInput>;
public sealed record DeleteDocumentCommand(DocumentKind Kind, Guid Id, long ExpectedVersion)
    : PermissionRequest<bool>(SalesPermissions.Document(Kind, "delete"));
public sealed record GetDocumentQuery(DocumentKind Kind, Guid Id)
    : PermissionRequest<DocumentResponse?>(SalesPermissions.Document(Kind, "read"));
public sealed record ListDocumentsQuery(DocumentKind Kind, int Page = 1, int PageSize = 20, string? Search = null,
    string? Status = null, Guid? CustomerId = null, Guid? OpportunityId = null, string? CustomField = null, string? CustomValue = null)
    : PermissionRequest<PagedResult<DocumentResponse>>(SalesPermissions.Document(Kind, "read")), IPagedRequest;
public sealed record ConvertQuoteCommand(Guid Id, ConvertQuoteInput Input)
    : PermissionRequest<DocumentResponse?>(SalesPermissions.QuotesConvert), IHasInput<ConvertQuoteInput>;

public sealed class CreateDocumentHandler(SalesDbContext db, ITenantContext tenant, ICustomFieldService fields, SalesOperations operations)
{
    public async Task<DocumentResponse> Handle(CreateDocumentCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, SalesMetadata.DocumentType(request.Kind), false, ct);
        var input = request.Input;
        if (request.Kind == DocumentKind.Order && input.ValidUntil is not null)
            SalesRules.Invalid("valid_until", "ValidUntil is available only on quotes.");
        await operations.DocumentReferencesAsync(input.CustomerId, input.OpportunityId, input.Currency, ct);
        var schema = await fields.LoadAsync(SalesMetadata.DocumentType(request.Kind), ct);
        var values = schema.PrepareWrite(input.CustomFields);
        var lines = input.Lines.Select(line => line.ToDomain()).ToArray();
        var number = await operations.NextNumberAsync(request.Kind, ct);
        DocumentResponse response;
        if (request.Kind == DocumentKind.Quote)
        {
            var quote = Quote.Create(tenant.RequiredTenantId, number, input.Title, input.CustomerId, input.OpportunityId,
                input.Currency, lines, values, input.ValidUntil);
            db.Quotes.Add(quote);
            await db.SaveChangesAsync(ct);
            response = DocumentResponse.From(quote, schema.Read(quote.CustomFields));
        }
        else
        {
            var order = Order.Create(tenant.RequiredTenantId, number, input.Title, input.CustomerId, input.OpportunityId, input.Currency, lines, values);
            db.Orders.Add(order);
            await db.SaveChangesAsync(ct);
            response = DocumentResponse.From(order, schema.Read(order.CustomFields));
        }
        await tx.CommitAsync(ct);
        return response;
    }
}
public sealed class UpdateDocumentHandler(SalesDbContext db, ITenantContext tenant, ICustomFieldService fields, SalesOperations operations)
{
    public async Task<DocumentResponse?> Handle(UpdateDocumentCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, SalesMetadata.DocumentType(request.Kind), false, ct);
        var input = request.Input.Values;
        DocumentResponse response;
        if (request.Kind == DocumentKind.Quote)
        {
            var quote = await operations.QuoteForUpdateAsync(request.Id, ct);
            if (quote is null) return null;
            SalesRules.Version(quote.Version, request.Input.ExpectedVersion);
            await operations.DocumentReferencesAsync(input.CustomerId, input.OpportunityId, input.Currency, ct);
            var schema = await fields.LoadAsync(SalesMetadata.QuoteType, ct);
            quote.Update(request.Input.ExpectedVersion, input.Title, input.CustomerId, input.OpportunityId, input.Currency,
                input.Lines.Select(line => line.ToDomain()), schema.PrepareWrite(input.CustomFields, quote.CustomFields), input.ValidUntil);
            await db.SaveChangesAsync(ct);
            response = DocumentResponse.From(quote, schema.Read(quote.CustomFields));
        }
        else
        {
            var order = await operations.OrderForUpdateAsync(request.Id, ct);
            if (order is null) return null;
            SalesRules.Version(order.Version, request.Input.ExpectedVersion);
            if (input.ValidUntil is not null) SalesRules.Invalid("valid_until", "ValidUntil is available only on quotes.");
            await operations.DocumentReferencesAsync(input.CustomerId, input.OpportunityId, input.Currency, ct);
            var schema = await fields.LoadAsync(SalesMetadata.OrderType, ct);
            order.Update(request.Input.ExpectedVersion, input.Title, input.CustomerId, input.OpportunityId, input.Currency,
                input.Lines.Select(line => line.ToDomain()), schema.PrepareWrite(input.CustomFields, order.CustomFields));
            await db.SaveChangesAsync(ct);
            response = DocumentResponse.From(order, schema.Read(order.CustomFields));
        }
        await tx.CommitAsync(ct);
        return response;
    }
}
public sealed class DocumentStatusHandler(SalesDbContext db, ITenantContext tenant, ICustomFieldService fields, SalesOperations operations)
{
    public async Task<DocumentResponse?> Handle(DocumentStatusCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, SalesMetadata.DocumentType(request.Kind), false, ct);
        var schema = await fields.LoadAsync(SalesMetadata.DocumentType(request.Kind), ct);
        DocumentResponse response;
        if (request.Kind == DocumentKind.Quote)
        {
            var quote = await operations.QuoteForUpdateAsync(request.Id, ct);
            if (quote is null) return null;
            quote.Transition(request.Input.ExpectedVersion, request.Input.Status, request.Input.Reason);
            await db.SaveChangesAsync(ct);
            response = DocumentResponse.From(quote, schema.Read(quote.CustomFields));
        }
        else
        {
            var order = await operations.OrderForUpdateAsync(request.Id, ct);
            if (order is null) return null;
            order.Transition(request.Input.ExpectedVersion, request.Input.Status, request.Input.Reason);
            await db.SaveChangesAsync(ct);
            response = DocumentResponse.From(order, schema.Read(order.CustomFields));
        }
        await tx.CommitAsync(ct);
        return response;
    }
}
public sealed class DeleteDocumentHandler(SalesDbContext db, SalesOperations operations)
{
    public async Task<bool> Handle(DeleteDocumentCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (request.Kind == DocumentKind.Quote)
        {
            var quote = await operations.QuoteForUpdateAsync(request.Id, ct);
            if (quote is null) return false;
            quote.EnsureDeletable(request.ExpectedVersion);
            db.Quotes.Remove(quote);
        }
        else
        {
            var order = await operations.OrderForUpdateAsync(request.Id, ct);
            if (order is null) return false;
            order.EnsureDeletable(request.ExpectedVersion);
            db.Orders.Remove(order);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
public sealed class GetDocumentHandler(SalesDbContext db, ICustomFieldService fields)
{
    public async Task<DocumentResponse?> Handle(GetDocumentQuery request, CancellationToken ct)
    {
        if (request.Kind == DocumentKind.Quote)
        {
            var quote = await db.Quotes.AsNoTracking().SingleOrDefaultAsync(q => q.Id == request.Id, ct);
            if (quote is null) return null;
            var schema = await fields.LoadAsync(SalesMetadata.QuoteType, ct);
            var orderId = await db.Orders.Where(o => o.SourceQuoteId == quote.Id).Select(o => (Guid?)o.Id).SingleOrDefaultAsync(ct);
            return DocumentResponse.From(quote, schema.Read(quote.CustomFields), orderId);
        }
        else
        {
            var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(q => q.Id == request.Id, ct);
            if (order is null) return null;
            var schema = await fields.LoadAsync(SalesMetadata.OrderType, ct);
            return DocumentResponse.From(order, schema.Read(order.CustomFields));
        }
    }
}
public sealed class ListDocumentsHandler(SalesDbContext db, ICustomFieldService fields)
{
    public async Task<PagedResult<DocumentResponse>> Handle(ListDocumentsQuery request, CancellationToken ct)
    {
        var schema = await fields.LoadAsync(SalesMetadata.DocumentType(request.Kind), ct);
        using var filter = request.CustomField is { } key ? JsonDocument.Parse(schema.CreateScalarFilter(key, request.CustomValue!).GetRawText()) : null;
        if (request.Kind == DocumentKind.Quote)
        {
            var query = Filter(db.Quotes.AsNoTracking(), request, filter);
            var count = await query.CountAsync(ct);
            var rows = await Page(query, request).ToArrayAsync(ct);
            var ids = rows.Select(q => q.Id).ToArray();
            var orderIds = await db.Orders.Where(o => o.SourceQuoteId != null && ids.Contains(o.SourceQuoteId.Value))
                .ToDictionaryAsync(o => o.SourceQuoteId!.Value, o => o.Id, ct);
            return new(rows.Select(q => DocumentResponse.From(q, schema.Read(q.CustomFields),
                orderIds.TryGetValue(q.Id, out var order) ? order : null)).ToArray(), request.Page, request.PageSize, count);
        }
        else
        {
            var query = Filter(db.Orders.AsNoTracking(), request, filter);
            var count = await query.CountAsync(ct);
            var rows = await Page(query, request).ToArrayAsync(ct);
            return new(rows.Select(o => DocumentResponse.From(o, schema.Read(o.CustomFields))).ToArray(), request.Page, request.PageSize, count);
        }
    }
    private static IQueryable<T> Filter<T>(IQueryable<T> query, ListDocumentsQuery request, JsonDocument? filter) where T : TenantEntity
    {
        if (filter is not null) query = query.Where(d => EF.Functions.JsonContains(EF.Property<JsonDocument>(d, "_customFields"), filter));
        if (!string.IsNullOrWhiteSpace(request.Search)) query = query.Where(d => EF.Property<string>(d, "Title").Contains(request.Search.Trim()) ||
            EF.Property<string>(d, "Number").Contains(request.Search.Trim()));
        if (request.Status is { } status) query = query.Where(d => EF.Property<string>(d, "Status") == status);
        if (request.CustomerId is { } customer) query = query.Where(d => EF.Property<Guid>(d, "CustomerId") == customer);
        if (request.OpportunityId is { } opportunity) query = query.Where(d => EF.Property<Guid?>(d, "OpportunityId") == opportunity);
        return query;
    }
    private static IQueryable<T> Page<T>(IQueryable<T> query, ListDocumentsQuery request) where T : TenantEntity =>
        query.OrderByDescending(d => d.CreatedAt).ThenBy(d => d.Id).Skip((request.Page - 1) * request.PageSize).Take(request.PageSize);
}
public sealed class ConvertQuoteHandler(SalesDbContext db, ITenantContext tenant, ICustomFieldService fields, SalesOperations operations)
{
    public async Task<DocumentResponse?> Handle(ConvertQuoteCommand request, CancellationToken ct)
    {
        await operations.RequireAsync(ct, SalesPermissions.QuotesRead, SalesPermissions.OrdersCreate, SalesPermissions.OrdersRead);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, SalesMetadata.OrderType, false, ct);
        var quote = await operations.QuoteForUpdateAsync(request.Id, ct);
        if (quote is null) return null;
        var schema = await fields.LoadAsync(SalesMetadata.OrderType, ct);
        if (quote.Status == "Converted")
        {
            SalesRules.Version(quote.Version - 1, request.Input.ExpectedVersion);
            var existing = await db.Orders.SingleAsync(o => o.SourceQuoteId == quote.Id, ct);
            // Returning the first result is idempotent; a retry never overwrites order values.
            return DocumentResponse.From(existing, schema.Read(existing.CustomFields));
        }
        SalesRules.Version(quote.Version, request.Input.ExpectedVersion);
        if (quote.Status != "Accepted") SalesRules.Conflict("quote_not_accepted", "Only an accepted quote can become an order.");
        await operations.DocumentReferencesAsync(quote.CustomerId, quote.OpportunityId, quote.Currency, ct);
        var values = schema.PrepareWrite(request.Input.OrderCustomFields);
        var number = await operations.NextNumberAsync(DocumentKind.Order, ct);
        var order = Order.Create(tenant.RequiredTenantId, number, quote.Title, quote.CustomerId, quote.OpportunityId,
            quote.Currency, quote.Lines, values, quote.Id);
        quote.MarkConverted(request.Input.ExpectedVersion);
        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return DocumentResponse.From(order, schema.Read(order.CustomFields));
    }
}
