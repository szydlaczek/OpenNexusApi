using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Directory.Domain;

public sealed class DirectoryActor(Guid tenantId, bool isOwner, IEnumerable<string> permissions)
{
    private readonly HashSet<string> permissions = permissions.ToHashSet(StringComparer.Ordinal);
    public Guid TenantId { get; } = DomainRules.Identifier(tenantId, "tenant_id");
    public bool IsOwner { get; } = isOwner;

    public void EnsureTenant(Guid tenantId)
    {
        if (TenantId != tenantId) throw new DomainException("cross_tenant_grant", "Access cannot cross tenant boundaries.", DomainFailure.AccessDenied);
    }

    public void EnsureCanGrant(IEnumerable<string> requested)
    {
        if (!requested.All(permissions.Contains))
            throw new DomainException("grant_exceeds_access", "Cannot grant permissions beyond current access.", DomainFailure.AccessDenied);
    }

    public void EnsureCanManage(Role role)
    {
        EnsureTenant(role.TenantId);
        if (role.IsOwner && !IsOwner)
            throw new DomainException("owner_grant_denied", "Only an Owner can grant or manage Owner membership.", DomainFailure.AccessDenied);
        if (!role.IsOwner) EnsureCanGrant(role.Permissions);
    }
}
