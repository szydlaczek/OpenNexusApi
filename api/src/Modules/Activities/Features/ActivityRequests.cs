using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Activities.Contracts;
using OpenNexus.Modules.Activities.Domain;
using OpenNexus.Modules.Activities.Permissions;
using OpenNexus.Modules.Activities.Persistence;
using OpenNexus.Modules.Activities.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Activities.Features;

public sealed record CreateActivityCommand(ActivityInput Input) : PermissionRequest<ActivityResponse>(ActivityPermissions.Create), IHasInput<ActivityInput>;
public sealed record UpdateActivityCommand(Guid Id, UpdateActivityInput Input) : PermissionRequest<ActivityResponse?>(ActivityPermissions.Update), IHasInput<UpdateActivityInput>;
public sealed record UpdateActivityBasicDetailsCommand(Guid Id, UpdateActivityBasicDetailsInput Input)
    : PermissionRequest<ActivityResponse?>(ActivityPermissions.Update), IHasInput<UpdateActivityBasicDetailsInput>
{
    public override string ToString() => nameof(UpdateActivityBasicDetailsCommand);
}
public sealed record CompleteActivityCommand(Guid Id, long ExpectedVersion) : PermissionRequest<ActivityResponse?>(ActivityPermissions.Update);
public sealed record ReopenActivityCommand(Guid Id, long ExpectedVersion) : PermissionRequest<ActivityResponse?>(ActivityPermissions.Update);
public sealed record DeleteActivityCommand(Guid Id, long ExpectedVersion) : PermissionRequest<bool>(ActivityPermissions.Delete);
public sealed record GetActivityQuery(Guid Id) : PermissionRequest<ActivityResponse?>(ActivityPermissions.Read);
public sealed record ListActivitiesQuery(int Page = 1, int PageSize = 20, string? Search = null, string? Kind = null,
    string? Status = null, Guid? CustomerId = null, Guid? ContactId = null, DateTimeOffset? DueBefore = null,
    string? CustomField = null, string? CustomValue = null) : PermissionRequest<PagedResult<ActivityResponse>>(ActivityPermissions.Read), IPagedRequest
{
    // Wolverine diagnostics can format the whole request, including rejected filters.
    public override string ToString() => nameof(ListActivitiesQuery);
}

public sealed class CreateActivityHandler(ActivitiesDbContext db, ITenantContext tenant, ICustomFieldService fields, ActivityReferencesGuard references)
{
    public async Task<ActivityResponse> Handle(CreateActivityCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, ActivitiesMetadata.EntityType, false, ct);
        var input = request.Input;
        await references.EnsureAsync(input.CustomerId, input.ContactId, ct);
        var schema = await fields.LoadAsync(ActivitiesMetadata.EntityType, ct);
        var activity = Activity.Create(tenant.RequiredTenantId, input.Subject, input.Kind, input.Status, input.Description, input.CustomerId,
            input.ContactId, input.DueAt, input.StartsAt, input.EndsAt, schema.PrepareWrite(input.CustomFields));
        db.Activities.Add(activity);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ActivityResponse.From(activity, schema.Read(activity.CustomFields));
    }
}
public sealed class UpdateActivityHandler(ActivitiesDbContext db, ITenantContext tenant, ICustomFieldService fields, ActivityReferencesGuard references)
{
    public async Task<ActivityResponse?> Handle(UpdateActivityCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, ActivitiesMetadata.EntityType, false, ct);
        var activity = await db.Activities.FromSqlInterpolated($"SELECT * FROM activities.activities WHERE \"Id\" = {request.Id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (activity is null) return null;
        activity.EnsureVersion(request.Input.ExpectedVersion);
        var input = request.Input.Values;
        await references.EnsureAsync(input.CustomerId, input.ContactId, ct);
        var schema = await fields.LoadAsync(ActivitiesMetadata.EntityType, ct);
        activity.Update(request.Input.ExpectedVersion, input.Subject, input.Kind, input.Status, input.Description, input.CustomerId,
            input.ContactId, input.DueAt, input.StartsAt, input.EndsAt, schema.PrepareWrite(input.CustomFields, activity.CustomFields));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ActivityResponse.From(activity, schema.Read(activity.CustomFields));
    }
}
public sealed class UpdateActivityBasicDetailsHandler(ActivitiesDbContext db, ITenantContext tenant, ICustomFieldService fields)
{
    public async Task<ActivityResponse?> Handle(UpdateActivityBasicDetailsCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, ActivitiesMetadata.EntityType, false, ct);
        var activity = await db.Activities.FromSqlInterpolated($"SELECT * FROM activities.activities WHERE \"Id\" = {request.Id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (activity is null) return null;
        var input = request.Input;
        activity.UpdateBasics(input.ExpectedVersion, input.Subject, input.Description, input.DueAt);
        var schema = await fields.LoadAsync(ActivitiesMetadata.EntityType, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ActivityResponse.From(activity, schema.Read(activity.CustomFields));
    }
}
public sealed class CompleteActivityHandler(ActivitiesDbContext db, ITenantContext tenant, ICustomFieldService fields, TimeProvider clock)
{
    public async Task<ActivityResponse?> Handle(CompleteActivityCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, ActivitiesMetadata.EntityType, false, ct);
        var activity = await db.Activities.FromSqlInterpolated($"SELECT * FROM activities.activities WHERE \"Id\" = {request.Id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (activity is null) return null;
        activity.CompleteTask(request.ExpectedVersion, clock.GetUtcNow());
        var schema = await fields.LoadAsync(ActivitiesMetadata.EntityType, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ActivityResponse.From(activity, schema.Read(activity.CustomFields));
    }
}
public sealed class ReopenActivityHandler(ActivitiesDbContext db, ITenantContext tenant, ICustomFieldService fields)
{
    public async Task<ActivityResponse?> Handle(ReopenActivityCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, ActivitiesMetadata.EntityType, false, ct);
        var activity = await db.Activities.FromSqlInterpolated($"SELECT * FROM activities.activities WHERE \"Id\" = {request.Id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (activity is null) return null;
        activity.ReopenTask(request.ExpectedVersion);
        var schema = await fields.LoadAsync(ActivitiesMetadata.EntityType, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ActivityResponse.From(activity, schema.Read(activity.CustomFields));
    }
}
public sealed class DeleteActivityHandler(ActivitiesDbContext db, ITenantContext tenant)
{
    public async Task<bool> Handle(DeleteActivityCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var activity = await db.Activities.FromSqlInterpolated($"SELECT * FROM activities.activities WHERE \"Id\" = {request.Id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (activity is null) return false;
        activity.EnsureVersion(request.ExpectedVersion);
        db.Activities.Remove(activity);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
public sealed class GetActivityHandler(ActivitiesDbContext db, ICustomFieldService fields)
{
    public async Task<ActivityResponse?> Handle(GetActivityQuery request, CancellationToken ct)
    {
        var activity = await db.Activities.AsNoTracking().SingleOrDefaultAsync(activity => activity.Id == request.Id, ct);
        if (activity is null) return null;
        var schema = await fields.LoadAsync(ActivitiesMetadata.EntityType, ct);
        return ActivityResponse.From(activity, schema.Read(activity.CustomFields));
    }
}
public sealed class ListActivitiesHandler(ActivitiesDbContext db, ICustomFieldService fields)
{
    public async Task<PagedResult<ActivityResponse>> Handle(ListActivitiesQuery request, CancellationToken ct)
    {
        var schema = await fields.LoadAsync(ActivitiesMetadata.EntityType, ct);
        var query = db.Activities.AsNoTracking();
        using var filter = request.CustomField is { } key ? JsonDocument.Parse(schema.CreateScalarFilter(key, request.CustomValue!).GetRawText()) : null;
        if (filter is not null) query = query.Where(activity => EF.Functions.JsonContains(EF.Property<JsonDocument>(activity, "_customFields"), filter));
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var search = request.Search.Trim();
            query = query.Where(activity => activity.Subject.Contains(search) || activity.Description != null && activity.Description.Contains(search));
        }
        if (request.Kind is { } kind) { var value = Enum.Parse<ActivityKind>(kind); query = query.Where(activity => activity.Kind == value); }
        if (request.Status is { } status) { var value = Enum.Parse<ActivityStatus>(status); query = query.Where(activity => activity.Status == value); }
        if (request.CustomerId is { } customer) query = query.Where(activity => activity.CustomerId == customer);
        if (request.ContactId is { } contact) query = query.Where(activity => activity.ContactId == contact);
        if (request.DueBefore is { } dueBefore) { var value = dueBefore.ToUniversalTime(); query = query.Where(activity => activity.DueAt <= value); }
        var total = await query.CountAsync(ct);
        var activities = await query.OrderBy(activity => activity.DueAt == null).ThenBy(activity => activity.DueAt)
            .ThenBy(activity => activity.CreatedAt).ThenBy(activity => activity.Id)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToArrayAsync(ct);
        return new(activities.Select(activity => ActivityResponse.From(activity, schema.Read(activity.CustomFields))).ToArray(), request.Page, request.PageSize, total);
    }
}
