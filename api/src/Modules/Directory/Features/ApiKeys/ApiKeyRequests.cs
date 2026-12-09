using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Features.ApiKeys;

public sealed record ListApiKeysQuery(int Page = 1, int PageSize = 20) : HumanPermissionRequest<PagedResult<ApiKeyResponse>>(DirectoryPermissions.ApiKeysRead), IPagedRequest;
public sealed record GetApiKeyQuery(Guid Id) : HumanPermissionRequest<ApiKeyResponse?>(DirectoryPermissions.ApiKeysRead);
public sealed record GetApiKeyPermissionsQuery() : HumanPermissionRequest<IReadOnlyList<string>>(DirectoryPermissions.ApiKeysRead);
public sealed record CreateApiKeyCommand(CreateApiKeyInput Input) : HumanPermissionRequest<IssuedApiKeyResponse>(DirectoryPermissions.ApiKeysManage), IHasInput<CreateApiKeyInput>;
public sealed record UpdateApiKeyCommand(Guid Id, UpdateApiKeyInput Input) : HumanPermissionRequest<ApiKeyResponse?>(DirectoryPermissions.ApiKeysManage), IHasInput<UpdateApiKeyInput>;
public sealed record RotateApiKeyCommand(Guid Id, RotateApiKeyInput Input) : HumanPermissionRequest<IssuedApiKeyResponse?>(DirectoryPermissions.ApiKeysManage), IHasInput<RotateApiKeyInput>;
public sealed record RevokeApiKeyCommand(Guid Id, RevokeApiKeyInput Input) : HumanPermissionRequest<ApiKeyResponse?>(DirectoryPermissions.ApiKeysManage), IHasInput<RevokeApiKeyInput>;

public sealed class ListApiKeysHandler(DirectoryDbContext db)
{
    public async Task<PagedResult<ApiKeyResponse>> Handle(ListApiKeysQuery query, CancellationToken ct)
    {
        var count = await db.ApiKeys.CountAsync(ct);
        var rows = await db.ApiKeys.AsNoTracking().OrderBy(k => k.Name).ThenBy(k => k.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToArrayAsync(ct);
        return new(rows.Select(ApiKeyResponse.From).ToArray(), query.Page, query.PageSize, count);
    }
}
public sealed class GetApiKeyHandler(DirectoryDbContext db)
{
    public async Task<ApiKeyResponse?> Handle(GetApiKeyQuery query, CancellationToken ct)
    {
        var key = await db.ApiKeys.AsNoTracking().SingleOrDefaultAsync(k => k.Id == query.Id, ct);
        return key is null ? null : ApiKeyResponse.From(key);
    }
}
public sealed class GetApiKeyPermissionsHandler(PermissionCatalog catalog, IUserAccessService access, ICurrentUser user, ITenantContext tenant)
{
    public async Task<IReadOnlyList<string>> Handle(GetApiKeyPermissionsQuery query, CancellationToken ct)
    {
        var current = await access.GetAccessAsync(user.Principal, tenant.RequiredTenantId, ct);
        return catalog.ApiKeyPermissions.Where(current.Permissions.Contains).ToArray();
    }
}
public sealed class ApiKeyAdministration(DirectoryDbContext db, DirectoryOperations operations, ICurrentUser user, PermissionCatalog catalog)
{
    // Call after taking the tenant lock. Do not reuse the pre-lock authorization snapshot.
    public async Task<(Membership Sponsor, DirectoryActor Actor)> CurrentActorAsync(CancellationToken ct)
    {
        var identity = ExternalIdentity.From(user.Principal);
        if (identity is null || ApiKeyPrincipal.IsMachine(user.Principal)) throw new RequestAccessDeniedException();
        var member = await db.Memberships.AsNoTracking().Include(m => m.Roles).ThenInclude(a => a.Role)
            .SingleOrDefaultAsync(m => m.TenantId == operations.TenantId && m.IsActive &&
                m.User.Issuer == identity.Issuer && m.User.Subject == identity.Subject, ct);
        if (member is null) throw new RequestAccessDeniedException();
        var owner = member.Roles.Any(a => a.Role.IsOwner);
        var grants = (owner ? catalog.All : member.Roles.SelectMany(a => a.Role.Permissions)).Where(catalog.Contains).ToArray();
        if (!grants.Contains(DirectoryPermissions.ApiKeysManage)) throw new RequestAccessDeniedException();
        return (member, new DirectoryActor(operations.TenantId, owner, grants));
    }
}
public sealed class CreateApiKeyHandler(DirectoryDbContext db, DirectoryOperations operations, ApiKeyAdministration administration, PermissionCatalog catalog, TimeProvider time)
{
    public async Task<IssuedApiKeyResponse> Handle(CreateApiKeyCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await operations.LockActiveTenantAsync(ct);
        var actor = await administration.CurrentActorAsync(ct);
        var id = Guid.NewGuid(); var credential = ApiKeyCredentials.Generate(id);
        var key = ApiKey.Create(operations.TenantId, id, actor.Sponsor.Id, request.Input.Name, request.Input.Permissions,
            ApiKeyCredentials.Hash(credential), request.Input.ExpiresAt, time.GetUtcNow(), actor.Actor, catalog.ApiKeyPermissions);
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return new(ApiKeyResponse.From(key), credential);
    }
}
public sealed class UpdateApiKeyHandler(DirectoryDbContext db, DirectoryOperations operations, ApiKeyAdministration administration, PermissionCatalog catalog)
{
    public async Task<ApiKeyResponse?> Handle(UpdateApiKeyCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await operations.LockActiveTenantAsync(ct);
        var actor = await administration.CurrentActorAsync(ct);
        var key = await db.ApiKeys.SingleOrDefaultAsync(k => k.Id == request.Id, ct);
        if (key is null) return null;
        key.Update(request.Input.ExpectedVersion!.Value, request.Input.Name, request.Input.Permissions, actor.Actor, catalog.ApiKeyPermissions);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ApiKeyResponse.From(key);
    }
}
public sealed class RotateApiKeyHandler(DirectoryDbContext db, DirectoryOperations operations, ApiKeyAdministration administration, TimeProvider time)
{
    public async Task<IssuedApiKeyResponse?> Handle(RotateApiKeyCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await operations.LockActiveTenantAsync(ct);
        var actor = await administration.CurrentActorAsync(ct);
        var key = await db.ApiKeys.SingleOrDefaultAsync(k => k.Id == request.Id, ct);
        if (key is null) return null;
        var credential = ApiKeyCredentials.Generate(key.Id);
        key.Rotate(request.Input.ExpectedVersion!.Value, ApiKeyCredentials.Hash(credential), request.Input.ExpiresAt, time.GetUtcNow(), actor.Actor);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return new(ApiKeyResponse.From(key), credential);
    }
}
public sealed class RevokeApiKeyHandler(DirectoryDbContext db, DirectoryOperations operations, ApiKeyAdministration administration, TimeProvider time)
{
    public async Task<ApiKeyResponse?> Handle(RevokeApiKeyCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await operations.LockActiveTenantAsync(ct);
        var actor = await administration.CurrentActorAsync(ct);
        var key = await db.ApiKeys.SingleOrDefaultAsync(k => k.Id == request.Id, ct);
        if (key is null) return null;
        key.Revoke(request.Input.ExpectedVersion!.Value, time.GetUtcNow(), actor.Actor);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ApiKeyResponse.From(key);
    }
}
