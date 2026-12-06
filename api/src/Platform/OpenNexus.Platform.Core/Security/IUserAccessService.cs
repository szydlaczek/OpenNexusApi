using System.Security.Claims;

namespace OpenNexus.Platform.Core.Security;

public interface IUserAccessService
{
    Task<TenantAccess> GetAccessAsync(ClaimsPrincipal principal, Guid tenantId, CancellationToken cancellationToken);
}

public sealed record TenantAccess(bool IsActive, bool IsOwner, IReadOnlySet<string> Permissions)
{
    public static TenantAccess Denied { get; } = new(false, false, new HashSet<string>());
}
