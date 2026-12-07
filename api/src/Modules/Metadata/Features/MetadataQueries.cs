using Mediator;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Metadata.Features;

public sealed record ListEntitiesQuery : MembershipRequest<IReadOnlyList<EntitySummaryResponse>>;
public sealed record GetEntityMetadataQuery(string EntityType) : MembershipRequest<EntityMetadataResponse?>;

public sealed class ListEntitiesHandler(EntityMetadataRegistry registry, IUserAccessService accessService, ICurrentUser user, ITenantContext tenant)
    : IRequestHandler<ListEntitiesQuery, IReadOnlyList<EntitySummaryResponse>>
{
    public async ValueTask<IReadOnlyList<EntitySummaryResponse>> Handle(ListEntitiesQuery request, CancellationToken ct)
    {
        var access = await accessService.GetAccessAsync(user.Principal, tenant.RequiredTenantId, ct);
        return registry.Entities.Where(entity => access.Permissions.Contains(entity.ReadPermission))
            .Select(entity => new EntitySummaryResponse(entity.EntityType, entity.Module, entity.Label)).ToArray();
    }
}

public sealed class GetEntityMetadataHandler(EntityMetadataRegistry registry, ICustomFieldService fields,
    IUserAccessService accessService, ICurrentUser user, ITenantContext tenant) : IRequestHandler<GetEntityMetadataQuery, EntityMetadataResponse?>
{
    public async ValueTask<EntityMetadataResponse?> Handle(GetEntityMetadataQuery request, CancellationToken ct)
    {
        var entity = registry.Find(request.EntityType);
        if (entity is null) return null;
        var access = await accessService.GetAccessAsync(user.Principal, tenant.RequiredTenantId, ct);
        if (!access.Permissions.Contains(entity.ReadPermission)) throw new RequestAccessDeniedException();
        var schema = await fields.LoadAsync(entity.EntityType, ct);
        return new(entity.EntityType, entity.Module, entity.Label, entity.Fields, schema.IsConfigured, schema.Fields);
    }
}
