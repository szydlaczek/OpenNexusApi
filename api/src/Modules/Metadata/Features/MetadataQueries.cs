using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Services;
using FluentValidation;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Metadata.Features;

public sealed record ListEntitiesQuery : MembershipRequest<IReadOnlyList<EntitySummaryResponse>>;
public sealed record GetEntityMetadataQuery(string EntityType) : MembershipRequest<EntityMetadataResponse?>;
public sealed record GetEntityOperationsQuery(string EntityType) : MembershipRequest<EntityOperationsResponse?>;

public sealed class GetEntityOperationsValidator : AbstractValidator<GetEntityOperationsQuery>
{
    public GetEntityOperationsValidator() => RuleFor(query => query.EntityType).NotEmpty().MaximumLength(100);
}

public sealed class GetEntityOperationsHandler(EntityMetadataRegistry registry, IUserAccessService accessService, ICurrentUser user, ITenantContext tenant)
{
    public async ValueTask<EntityOperationsResponse?> Handle(GetEntityOperationsQuery request, CancellationToken ct)
    {
        var entity = registry.Find(request.EntityType);
        if (entity is null) return null;
        var access = await accessService.GetAccessAsync(user.Principal, tenant.RequiredTenantId, ct);
        if (!access.Permissions.Contains(entity.ReadPermission)) throw new RequestAccessDeniedException();
        return new(entity.EntityType, "entity", OperationCapabilities.For(entity, access));
    }
}

public sealed class ListEntitiesHandler(EntityMetadataRegistry registry, IUserAccessService accessService, ICurrentUser user, ITenantContext tenant)
{
    public async ValueTask<IReadOnlyList<EntitySummaryResponse>> Handle(ListEntitiesQuery request, CancellationToken ct)
    {
        var access = await accessService.GetAccessAsync(user.Principal, tenant.RequiredTenantId, ct);
        return registry.Entities.Where(entity => access.Permissions.Contains(entity.ReadPermission))
            .Select(entity => new EntitySummaryResponse(entity.EntityType, entity.Module, entity.Label)).ToArray();
    }
}

public sealed class GetEntityMetadataHandler(EntityMetadataRegistry registry, ICustomFieldService fields,
    IUserAccessService accessService, ICurrentUser user, ITenantContext tenant)
{
    public async ValueTask<EntityMetadataResponse?> Handle(GetEntityMetadataQuery request, CancellationToken ct)
    {
        var entity = registry.Find(request.EntityType);
        if (entity is null) return null;
        var access = await accessService.GetAccessAsync(user.Principal, tenant.RequiredTenantId, ct);
        if (!access.Permissions.Contains(entity.ReadPermission)) throw new RequestAccessDeniedException();
        var schema = await fields.LoadAsync(entity.EntityType, ct);
        return new(entity.EntityType, entity.Module, entity.Label, entity.Fields, schema.IsConfigured, schema.Fields,
            OperationCapabilities.For(entity, access));
    }
}
