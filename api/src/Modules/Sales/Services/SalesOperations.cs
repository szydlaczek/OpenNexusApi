using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.PublicContracts;
using OpenNexus.Modules.Contacts.PublicContracts;
using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Modules.Sales.Permissions;
using OpenNexus.Modules.Sales.Persistence;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Sales.Services;

public sealed class SalesOperations(SalesDbContext db, ITenantContext tenant, ICurrentUser user,
    IUserAccessService access, ICustomerLookup customers, IContactLookup contacts)
{
    public async Task RequireAsync(CancellationToken ct, params string[] permissions)
    {
        var grants = await access.GetAccessAsync(user.Principal, tenant.RequiredTenantId, ct);
        if (!grants.IsActive || permissions.Any(p => !grants.Permissions.Contains(p))) throw new RequestAccessDeniedException();
    }
    public async Task CustomerAsync(Guid? id, CancellationToken ct)
    {
        if (id is null) return;
        await RequireAsync(ct, CustomerReferences.ReadPermission);
        if (!await customers.ExistsAsync(id.Value, ct)) Unavailable("CustomerId", "The selected customer is unavailable in this tenant.");
    }
    public async Task ContactAsync(Guid? id, Guid? customerId, CancellationToken ct)
    {
        if (id is null) return;
        await RequireAsync(ct, ContactReferences.ReadPermission);
        var contact = await contacts.FindAsync(id.Value, ct);
        if (contact is null || !OpportunityContactPolicy.MatchesCustomer(customerId, contact.CustomerId))
            Unavailable("ContactId", "The selected contact is unavailable for this customer in this tenant.");
    }
    public async Task DocumentReferencesAsync(Guid customerId, Guid? opportunityId, string currency, CancellationToken ct)
    {
        await CustomerAsync(customerId, ct);
        if (opportunityId is null) return;
        await RequireAsync(ct, SalesPermissions.OpportunitiesRead);
        var opportunity = await OpportunityForUpdateAsync(opportunityId.Value, ct);
        if (opportunity is null) Unavailable("OpportunityId", "The selected opportunity is unavailable in this tenant.");
        if (opportunity!.CustomerId is { } customer && customer != customerId || opportunity.Currency != SalesRules.Currency(currency))
            Unavailable("OpportunityId", "The opportunity customer and currency must match the document.");
    }
    public async Task EnsureOpportunityReferencesRemainCompatibleAsync(Guid id, Guid? customerId, string currency, CancellationToken ct)
    {
        var code = SalesRules.Currency(currency);
        // Caller holds the opportunity row lock, also acquired by document link writes.
        var conflictingQuotes = await db.Quotes.AnyAsync(q => q.OpportunityId == id &&
            (q.Currency != code || customerId != null && q.CustomerId != customerId), ct);
        var conflictingOrders = await db.Orders.AnyAsync(q => q.OpportunityId == id &&
            (q.Currency != code || customerId != null && q.CustomerId != customerId), ct);
        if (conflictingQuotes || conflictingOrders)
            SalesRules.Conflict("opportunity_documents", "Linked documents require the existing customer and currency.");
    }
    public async Task<PipelineStage> StageAsync(Guid pipelineId, Guid stageId, bool requireSelectable, CancellationToken ct)
    {
        if (requireSelectable) await RequireAsync(ct, SalesPermissions.PipelinesRead);
        var pipeline = await PipelineForUpdateAsync(pipelineId, ct);
        var stage = pipeline?.Stages.SingleOrDefault(s => s.Id == stageId);
        if (stage is null || requireSelectable && (!pipeline!.IsActive || !stage.IsActive))
            Unavailable("StageId", "The selected pipeline stage is unavailable in this tenant.");
        return stage!;
    }
    public Task<Pipeline?> PipelineForUpdateAsync(Guid id, CancellationToken ct) => db.Pipelines
        .FromSqlInterpolated($"SELECT * FROM sales.pipelines WHERE \"Id\" = {id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE")
        .Include(p => p.Stages).AsSplitQuery().SingleOrDefaultAsync(ct);
    public Task<Opportunity?> OpportunityForUpdateAsync(Guid id, CancellationToken ct) => db.Opportunities
        .FromSqlInterpolated($"SELECT * FROM sales.opportunities WHERE \"Id\" = {id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE")
        .SingleOrDefaultAsync(ct);
    public Task<Quote?> QuoteForUpdateAsync(Guid id, CancellationToken ct) => db.Quotes
        .FromSqlInterpolated($"SELECT * FROM sales.quotes WHERE \"Id\" = {id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE")
        .SingleOrDefaultAsync(ct);
    public Task<Order?> OrderForUpdateAsync(Guid id, CancellationToken ct) => db.Orders
        .FromSqlInterpolated($"SELECT * FROM sales.orders WHERE \"Id\" = {id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE")
        .SingleOrDefaultAsync(ct);
    public async Task<string> NextNumberAsync(DocumentKind kind, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Document allocation requires the business transaction.");
        var prefix = kind == DocumentKind.Quote ? "Q" : "SO";
        var year = DateTimeOffset.UtcNow.Year;
        var values = await db.Database.SqlQuery<long>($"""
            INSERT INTO sales.document_sequences ("TenantId", "Kind", "Year", "LastValue")
            VALUES ({tenant.RequiredTenantId}, {prefix}, {year}, 1)
            ON CONFLICT ("TenantId", "Kind", "Year")
            DO UPDATE SET "LastValue" = sales.document_sequences."LastValue" + 1
            RETURNING "LastValue" AS "Value"
            """).ToArrayAsync(ct);
        return $"{prefix}-{year}-{values.Single():D6}";
    }
    private static void Unavailable(string field, string message) => throw new ValidationException([new ValidationFailure(field, message)]);
}
