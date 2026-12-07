using System.Security.Claims;

namespace OpenNexus.Platform.Core.Security;

public interface ICurrentUser
{
    ClaimsPrincipal Principal { get; }
}
