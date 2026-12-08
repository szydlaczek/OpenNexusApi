using System.Diagnostics;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.Security;

namespace OpenNexusApi.Operations;

internal sealed class HttpAuditActor(ICurrentUser user) : IAuditActor
{
    public AuditActor Current
    {
        get
        {
            var identity = ExternalIdentity.From(user.Principal);
            return new AuditActor(identity?.Issuer, identity?.Subject,
                Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N"));
        }
    }
}
