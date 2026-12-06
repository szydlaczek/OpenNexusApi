using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Platform.Security;

internal sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;
internal sealed record ActiveMembershipRequirement : IAuthorizationRequirement;

internal sealed class PermissionAuthorizationHandler(
    ITenantContext tenantContext, IUserAccessService accessService) : IAuthorizationHandler
{
    public async Task HandleAsync(AuthorizationHandlerContext context)
    {
        if (!context.PendingRequirements.Any(requirement => requirement is PermissionRequirement or ActiveMembershipRequirement)) return;
        if (context.Resource is not HttpContext http || ExternalIdentity.From(context.User) is null ||
            tenantContext.TenantId is not { } tenantId) return;

        var access = await accessService.GetAccessAsync(context.User, tenantId, http.RequestAborted);
        if (!access.IsActive) return;
        foreach (var requirement in context.PendingRequirements.ToArray())
        {
            if (requirement is ActiveMembershipRequirement ||
                requirement is PermissionRequirement permission && access.Permissions.Contains(permission.Permission))
                context.Succeed(requirement);
        }
    }
}
