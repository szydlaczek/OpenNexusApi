using Microsoft.AspNetCore.Http;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Platform.MultiTenancy;

public sealed class HttpTenantContext(IHttpContextAccessor accessor) : ITenantContext
{
    public Guid? TenantId
    {
        get
        {
            var user = accessor.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated != true)
            {
                return null;
            }

            var claims = user.FindAll(PlatformClaims.TenantId).ToArray();
            return claims.Length == 1 && Guid.TryParse(claims[0].Value, out var id) && id != Guid.Empty
                ? id
                : null;
        }
    }
}
