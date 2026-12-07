using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Platform.Security;

internal sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public ClaimsPrincipal Principal => accessor.HttpContext?.User ?? new ClaimsPrincipal();
}
