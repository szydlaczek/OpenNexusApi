using OpenNexus.Platform.Application;
#if (guarded)
using OpenNexus.Platform.Core.Security;
#endif

namespace OpenNexus.Modules.__MODULE__.Features.__FEATURE__;

#if (guarded)
public sealed record __FEATURE__Query() : HumanPermissionRequest<__FEATURE__Response>(__FEATURE__Query.RequiredPermission.Name)
{
    public static PermissionDefinition RequiredPermission { get; } = new("__MODULEID__.__OPERATIONID__", AllowApiKey: false);

    // HumanPermissionRequest exposes an init property. Always authorize against the declaration.
    public override RequestAccess Access => new(true, RequiredPermission.Name, RequiresHumanIdentity: true);
}
#else
public sealed record __FEATURE__Query : MembershipRequest<__FEATURE__Response>;
#endif

public sealed record __FEATURE__Response;

public sealed class __FEATURE__Handler
{
    public ValueTask<__FEATURE__Response> Handle(__FEATURE__Query request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Define actor, permission and tenant-scoped record access before enabling reads.
        throw new RequestAccessDeniedException();
    }
}
