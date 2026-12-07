using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Domain;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexus.Modules.Metadata.Persistence;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;
using OpenNexus.Platform.Domain;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Metadata.Features;

public sealed record GetFieldQuery(Guid Id) : PermissionRequest<FieldDefinitionResponse?>(MetadataPermissions.Read);
public sealed record ListFieldsQuery(string EntityType, int Page = 1, int PageSize = 20, bool IncludeArchived = false)
    : PermissionRequest<PagedResult<FieldDefinitionResponse>>(MetadataPermissions.Read), IPagedRequest;
public sealed record CreateFieldCommand(CreateFieldInput Input) : PermissionRequest<FieldDefinitionResponse>(MetadataPermissions.Create), IHasInput<CreateFieldInput>;
public sealed record UpdateFieldCommand(Guid Id, UpdateFieldInput Input) : PermissionRequest<FieldDefinitionResponse?>(MetadataPermissions.Update), IHasInput<UpdateFieldInput>;
public sealed record ArchiveFieldCommand(Guid Id, long ExpectedVersion) : PermissionRequest<bool>(MetadataPermissions.Delete);

public sealed class CreateFieldValidator : AbstractValidator<CreateFieldInput>
{
    public CreateFieldValidator()
    {
        RuleFor(input => input.EntityType).NotEmpty().MaximumLength(100);
        RuleFor(input => input.Key).NotEmpty().Matches("^[a-z][a-z0-9_]{0,63}$");
        RuleFor(input => input.Type).Must(value => Enum.TryParse<CustomFieldType>(value, out var type) && Enum.IsDefined(type) && value == type.ToString());
        RuleFor(input => input.Configuration).NotNull();
    }
}
public sealed class UpdateFieldValidator : AbstractValidator<UpdateFieldInput>
{
    public UpdateFieldValidator()
    {
        RuleFor(input => input.ExpectedVersion).GreaterThan(0);
        RuleFor(input => input.Configuration).NotNull();
    }
}
public sealed class ListFieldsValidator : PagedRequestValidator<ListFieldsQuery>
{
    public ListFieldsValidator() => RuleFor(input => input.EntityType).NotEmpty().MaximumLength(100);
}
public sealed class ArchiveFieldValidator : AbstractValidator<ArchiveFieldCommand>
{
    public ArchiveFieldValidator() => RuleFor(input => input.ExpectedVersion).GreaterThan(0);
}

public sealed class GetFieldHandler(MetadataDbContext db) : IRequestHandler<GetFieldQuery, FieldDefinitionResponse?>
{
    public async ValueTask<FieldDefinitionResponse?> Handle(GetFieldQuery request, CancellationToken ct)
    {
        var field = await db.Fields.AsNoTracking().SingleOrDefaultAsync(field => field.Id == request.Id, ct);
        return field is null ? null : FieldDefinitionResponse.From(field);
    }
}
public sealed class ListFieldsHandler(MetadataDbContext db) : IRequestHandler<ListFieldsQuery, PagedResult<FieldDefinitionResponse>>
{
    public async ValueTask<PagedResult<FieldDefinitionResponse>> Handle(ListFieldsQuery request, CancellationToken ct)
    {
        var query = db.Fields.AsNoTracking().Where(field => field.EntityType == request.EntityType && (request.IncludeArchived || field.IsActive));
        var total = await query.CountAsync(ct);
        var fields = await query.OrderBy(field => field.DisplayOrder).ThenBy(field => field.Key)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToArrayAsync(ct);
        return new(fields.Select(FieldDefinitionResponse.From).ToArray(), request.Page, request.PageSize, total);
    }
}

public sealed class FieldDefinitionAccess(EntityMetadataRegistry registry, PermissionCatalog catalog, IUserAccessService accessService,
    ICurrentUser user, ITenantContext tenant)
{
    public EntityMetadata Entity(string type) => registry.Find(type) ?? throw new DomainException("unknown_entity_type", "The entity type is not registered.", DomainFailure.InvalidValue);
    public async Task EnsureCanConfigureAsync(FieldConfiguration configuration, CancellationToken ct)
    {
        var access = await accessService.GetAccessAsync(user.Principal, tenant.RequiredTenantId, ct);
        foreach (var permission in new[] { configuration.ReadPermission, configuration.WritePermission }.OfType<string>())
        {
            if (!catalog.Contains(permission)) throw new DomainException("unknown_field_permission", "Field permissions must be registered.", DomainFailure.InvalidValue);
            if (!access.Permissions.Contains(permission)) throw new RequestAccessDeniedException();
        }
    }
}

public sealed class CreateFieldHandler(MetadataDbContext db, ITenantContext tenant, FieldDefinitionAccess access)
    : IRequestHandler<CreateFieldCommand, FieldDefinitionResponse>
{
    public async ValueTask<FieldDefinitionResponse> Handle(CreateFieldCommand request, CancellationToken ct)
    {
        var input = request.Input;
        var entity = access.Entity(input.EntityType);
        if (entity.Fields.Any(field => field.Key.Equals(input.Key, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException("field_key_reserved", "This key belongs to a built-in field.", DomainFailure.InvalidValue);
        var configuration = input.Configuration.ToDomain();
        await access.EnsureCanConfigureAsync(configuration, ct);
        var field = CustomFieldDefinition.Create(tenant.RequiredTenantId, input.EntityType, input.Key, Enum.Parse<CustomFieldType>(input.Type), configuration);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, input.EntityType, true, ct);
        if (await db.Fields.CountAsync(field => field.EntityType == input.EntityType, ct) >= 100)
            throw new DomainException("field_limit", "An entity can have at most 100 definitions, including archived definitions.");
        db.Fields.Add(field);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return FieldDefinitionResponse.From(field);
    }
}

public sealed class UpdateFieldHandler(MetadataDbContext db, ITenantContext tenant, FieldDefinitionAccess access)
    : IRequestHandler<UpdateFieldCommand, FieldDefinitionResponse?>
{
    public async ValueTask<FieldDefinitionResponse?> Handle(UpdateFieldCommand request, CancellationToken ct)
    {
        var entityType = await db.Fields.Where(field => field.Id == request.Id).Select(field => field.EntityType).SingleOrDefaultAsync(ct);
        if (entityType is null) return null;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, entityType, true, ct);
        var field = await db.Fields.SingleAsync(field => field.Id == request.Id, ct);
        await access.EnsureCanConfigureAsync(FieldDefinitionResponse.From(field).Configuration.ToDomain(), ct);
        await access.EnsureCanConfigureAsync(request.Input.Configuration.ToDomain(), ct);
        field.Update(request.Input.Configuration.ToDomain(), request.Input.IsActive, request.Input.ExpectedVersion);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return FieldDefinitionResponse.From(field);
    }
}

public sealed class ArchiveFieldHandler(MetadataDbContext db, ITenantContext tenant, FieldDefinitionAccess access) : IRequestHandler<ArchiveFieldCommand, bool>
{
    public async ValueTask<bool> Handle(ArchiveFieldCommand request, CancellationToken ct)
    {
        var entityType = await db.Fields.Where(field => field.Id == request.Id).Select(field => field.EntityType).SingleOrDefaultAsync(ct);
        if (entityType is null) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, entityType, true, ct);
        var field = await db.Fields.SingleAsync(field => field.Id == request.Id, ct);
        await access.EnsureCanConfigureAsync(FieldDefinitionResponse.From(field).Configuration.ToDomain(), ct);
        field.Archive(request.ExpectedVersion);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
