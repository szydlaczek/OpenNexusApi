using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Sales.Contracts;
using OpenNexus.Modules.Contacts.PublicContracts;
using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Modules.Sales.Permissions;
using OpenNexus.Modules.Sales.Persistence;
using OpenNexus.Modules.Sales.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Sales.Features.Opportunities;

public sealed record CreateOpportunityCommand(OpportunityInput Input) : PermissionRequest<OpportunityResponse>(SalesPermissions.OpportunitiesCreate), IHasInput<OpportunityInput>;
public sealed record UpdateOpportunityCommand(Guid Id, UpdateOpportunityInput Input) : PermissionRequest<OpportunityResponse?>(SalesPermissions.OpportunitiesUpdate), IHasInput<UpdateOpportunityInput>;
public sealed record OpportunityStatusCommand(Guid Id, StatusInput Input) : PermissionRequest<OpportunityResponse?>(SalesPermissions.OpportunitiesUpdate), IHasInput<StatusInput>
{
    public override string ToString() => nameof(OpportunityStatusCommand);
}
public sealed record DeleteOpportunityCommand(Guid Id, long ExpectedVersion) : PermissionRequest<bool>(SalesPermissions.OpportunitiesDelete);
public sealed record GetOpportunityQuery(Guid Id) : PermissionRequest<OpportunityResponse?>(SalesPermissions.OpportunitiesRead);
public sealed record ListOpportunitiesQuery(int Page = 1, int PageSize = 20, string? Search = null, Guid? PipelineId = null,
    Guid? StageId = null, string? Status = null, Guid? CustomerId = null, string? Currency = null, string? CustomField = null, string? CustomValue = null, Guid? ContactId = null)
    : PermissionRequest<PagedResult<OpportunityResponse>>(SalesPermissions.OpportunitiesRead), IPagedRequest;

public sealed class CreateOpportunityHandler(SalesDbContext db, ITenantContext tenant, ICustomFieldService fields, SalesOperations operations)
{
    public async Task<OpportunityResponse> Handle(CreateOpportunityCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, SalesMetadata.OpportunityType, false, ct);
        var input = request.Input;
        await operations.CustomerAsync(input.CustomerId, ct);
        await operations.ContactAsync(input.ContactId, input.CustomerId, ct);
        var stage = await operations.StageAsync(input.PipelineId, input.StageId, true, ct);
        var schema = await fields.LoadAsync(SalesMetadata.OpportunityType, ct);
        var opportunity = Opportunity.Create(tenant.RequiredTenantId, input.Title, input.Description, input.PipelineId, input.StageId,
            stage.Probability, input.CustomerId, input.Amount, input.Currency, input.ExpectedCloseOn, schema.PrepareWrite(input.CustomFields), input.ContactId);
        db.Opportunities.Add(opportunity);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return OpportunityResponse.From(opportunity, schema.Read(opportunity.CustomFields));
    }
}
public sealed class UpdateOpportunityHandler(SalesDbContext db, ITenantContext tenant, ICustomFieldService fields, SalesOperations operations)
{
    public async Task<OpportunityResponse?> Handle(UpdateOpportunityCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, SalesMetadata.OpportunityType, false, ct);
        var opportunity = await operations.OpportunityForUpdateAsync(request.Id, ct);
        if (opportunity is null) return null;
        SalesRules.Version(opportunity.Version, request.Input.ExpectedVersion);
        var input = request.Input.Values;
        await operations.CustomerAsync(input.CustomerId, ct);
        await operations.ContactAsync(input.ContactId, input.CustomerId, ct);
        var moved = input.PipelineId != opportunity.PipelineId || input.StageId != opportunity.StageId;
        await operations.RequireAsync(ct, SalesPermissions.PipelinesRead);
        var stage = await operations.StageAsync(input.PipelineId, input.StageId, moved, ct);
        await operations.EnsureOpportunityReferencesRemainCompatibleAsync(opportunity.Id, input.CustomerId, input.Currency, ct);
        var schema = await fields.LoadAsync(SalesMetadata.OpportunityType, ct);
        opportunity.Update(request.Input.ExpectedVersion, input.Title, input.Description, input.PipelineId, input.StageId,
            moved ? stage.Probability : opportunity.Probability, input.CustomerId, input.Amount, input.Currency, input.ExpectedCloseOn,
            schema.PrepareWrite(input.CustomFields, opportunity.CustomFields), input.ContactId);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return OpportunityResponse.From(opportunity, schema.Read(opportunity.CustomFields));
    }
}
public sealed class OpportunityStatusHandler(SalesDbContext db, ITenantContext tenant, ICustomFieldService fields, SalesOperations operations)
{
    public async Task<OpportunityResponse?> Handle(OpportunityStatusCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, SalesMetadata.OpportunityType, false, ct);
        var opportunity = await operations.OpportunityForUpdateAsync(request.Id, ct);
        if (opportunity is null) return null;
        var stage = await operations.StageAsync(opportunity.PipelineId, opportunity.StageId, request.Input.Status == "Open", ct);
        var schema = await fields.LoadAsync(SalesMetadata.OpportunityType, ct);
        opportunity.Transition(request.Input.ExpectedVersion, request.Input.Status, request.Input.Reason, stage.Probability);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return OpportunityResponse.From(opportunity, schema.Read(opportunity.CustomFields));
    }
}
public sealed class DeleteOpportunityHandler(SalesDbContext db, SalesOperations operations)
{
    public async Task<bool> Handle(DeleteOpportunityCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var opportunity = await operations.OpportunityForUpdateAsync(request.Id, ct);
        if (opportunity is null) return false;
        opportunity.EnsureDeletable(request.ExpectedVersion);
        db.Opportunities.Remove(opportunity);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
public sealed class GetOpportunityHandler(SalesDbContext db, ICustomFieldService fields)
{
    public async Task<OpportunityResponse?> Handle(GetOpportunityQuery request, CancellationToken ct)
    {
        var opportunity = await db.Opportunities.AsNoTracking().SingleOrDefaultAsync(o => o.Id == request.Id, ct);
        if (opportunity is null) return null;
        var schema = await fields.LoadAsync(SalesMetadata.OpportunityType, ct);
        return OpportunityResponse.From(opportunity, schema.Read(opportunity.CustomFields));
    }
}
public sealed class ListOpportunitiesHandler(SalesDbContext db, ICustomFieldService fields, SalesOperations operations)
{
    public async Task<PagedResult<OpportunityResponse>> Handle(ListOpportunitiesQuery request, CancellationToken ct)
    {
        if (request.ContactId is not null) await operations.RequireAsync(ct, ContactReferences.ReadPermission);
        var schema = await fields.LoadAsync(SalesMetadata.OpportunityType, ct);
        var query = db.Opportunities.AsNoTracking();
        using var filter = request.CustomField is { } key ? JsonDocument.Parse(schema.CreateScalarFilter(key, request.CustomValue!).GetRawText()) : null;
        if (filter is not null) query = query.Where(o => EF.Functions.JsonContains(EF.Property<JsonDocument>(o, "_customFields"), filter));
        if (!string.IsNullOrWhiteSpace(request.Search)) query = query.Where(o => o.Title.Contains(request.Search.Trim()));
        if (request.PipelineId is { } pipeline) query = query.Where(o => o.PipelineId == pipeline);
        if (request.StageId is { } stage) query = query.Where(o => o.StageId == stage);
        if (request.Status is { } status) query = query.Where(o => o.Status == status);
        if (request.CustomerId is { } customer) query = query.Where(o => o.CustomerId == customer);
        if (request.ContactId is { } contact) query = query.Where(o => o.ContactId == contact);
        if (request.Currency is { } currency) { var code = SalesRules.Currency(currency); query = query.Where(o => o.Currency == code); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(o => o.ExpectedCloseOn == null).ThenBy(o => o.ExpectedCloseOn).ThenBy(o => o.Id)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToArrayAsync(ct);
        return new(rows.Select(o => OpportunityResponse.From(o, schema.Read(o.CustomFields))).ToArray(), request.Page, request.PageSize, total);
    }
}
