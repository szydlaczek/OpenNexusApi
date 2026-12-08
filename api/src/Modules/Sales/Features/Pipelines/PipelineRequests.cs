using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Sales.Contracts;
using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Modules.Sales.Permissions;
using OpenNexus.Modules.Sales.Persistence;
using OpenNexus.Modules.Sales.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.MultiTenancy;

namespace OpenNexus.Modules.Sales.Features.Pipelines;

public sealed record CreatePipelineCommand(PipelineInput Input) : PermissionRequest<PipelineResponse>(SalesPermissions.PipelinesCreate), IHasInput<PipelineInput>;
public sealed record UpdatePipelineCommand(Guid Id, UpdatePipelineInput Input) : PermissionRequest<PipelineResponse?>(SalesPermissions.PipelinesUpdate), IHasInput<UpdatePipelineInput>;
public sealed record DeletePipelineCommand(Guid Id, long ExpectedVersion) : PermissionRequest<bool>(SalesPermissions.PipelinesDelete);
public sealed record GetPipelineQuery(Guid Id) : PermissionRequest<PipelineResponse?>(SalesPermissions.PipelinesRead);
public sealed record ListPipelinesQuery(int Page = 1, int PageSize = 20, string? Search = null, bool? IsActive = null)
    : PermissionRequest<PagedResult<PipelineResponse>>(SalesPermissions.PipelinesRead), IPagedRequest;

public sealed class CreatePipelineHandler(SalesDbContext db, ITenantContext tenant)
{
    public async Task<PipelineResponse> Handle(CreatePipelineCommand request, CancellationToken ct)
    {
        var input = request.Input;
        var pipeline = Pipeline.Create(tenant.RequiredTenantId, input.Name, input.IsActive,
            input.Stages.Select(s => new StageDefinition(s.Id, s.Name, s.Probability, s.IsActive)));
        db.Pipelines.Add(pipeline);
        await db.SaveChangesAsync(ct);
        return PipelineResponse.From(pipeline);
    }
}
public sealed class UpdatePipelineHandler(SalesDbContext db, SalesOperations operations)
{
    public async Task<PipelineResponse?> Handle(UpdatePipelineCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var pipeline = await operations.PipelineForUpdateAsync(request.Id, ct);
        if (pipeline is null) return null;
        var existingStageIds = pipeline.Stages.Select(stage => stage.Id).ToHashSet();
        var input = request.Input.Values;
        pipeline.Update(request.Input.ExpectedVersion, input.Name, input.IsActive,
            input.Stages.Select(s => new StageDefinition(s.Id, s.Name, s.Probability, s.IsActive)));
        // Domain factories assign GUIDs before tracking; explicitly mark new children
        // Added so EF does not interpret their populated generated key as an existing row.
        foreach (var stage in pipeline.Stages.Where(stage => !existingStageIds.Contains(stage.Id)))
            db.Stages.Add(stage);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return PipelineResponse.From(pipeline);
    }
}
public sealed class DeletePipelineHandler(SalesDbContext db, SalesOperations operations)
{
    public async Task<bool> Handle(DeletePipelineCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var pipeline = await operations.PipelineForUpdateAsync(request.Id, ct);
        if (pipeline is null) return false;
        SalesRules.Version(pipeline.Version, request.ExpectedVersion);
        db.Pipelines.Remove(pipeline);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
public sealed class GetPipelineHandler(SalesDbContext db)
{
    public async Task<PipelineResponse?> Handle(GetPipelineQuery request, CancellationToken ct)
    {
        var pipeline = await db.Pipelines.AsNoTracking().Include(p => p.Stages).SingleOrDefaultAsync(p => p.Id == request.Id, ct);
        return pipeline is null ? null : PipelineResponse.From(pipeline);
    }
}
public sealed class ListPipelinesHandler(SalesDbContext db)
{
    public async Task<PagedResult<PipelineResponse>> Handle(ListPipelinesQuery request, CancellationToken ct)
    {
        var query = db.Pipelines.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(request.Search)) query = query.Where(p => p.Name.Contains(request.Search.Trim()));
        if (request.IsActive is { } active) query = query.Where(p => p.IsActive == active);
        var total = await query.CountAsync(ct);
        var pipelines = await query.OrderBy(p => p.Name).ThenBy(p => p.Id).Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize).Include(p => p.Stages).AsSplitQuery().ToArrayAsync(ct);
        return new(pipelines.Select(PipelineResponse.From).ToArray(), request.Page, request.PageSize, total);
    }
}
