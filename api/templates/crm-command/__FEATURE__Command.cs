using OpenNexus.Platform.Application;
#if (guarded)
using OpenNexus.Platform.Core.Security;
#endif

namespace OpenNexus.Modules.__MODULE__.Features.__FEATURE__;

public sealed record __FEATURE__Input;

public sealed record __FEATURE__Command(__FEATURE__Input Input)
#if (guarded)
    : HumanPermissionRequest<__FEATURE__Outcome>(__FEATURE__Command.RequiredPermission.Name), IHasInput<__FEATURE__Input>
{
    public static PermissionDefinition RequiredPermission { get; } = new("__MODULEID__.__OPERATIONID__", AllowApiKey: false);

    // HumanPermissionRequest exposes an init property. Always authorize against the declaration.
    public override RequestAccess Access => new(true, RequiredPermission.Name, RequiresHumanIdentity: true);
}
#else
    : MembershipRequest<__FEATURE__Outcome>, IHasInput<__FEATURE__Input>;
#endif

public sealed record __FEATURE__Outcome;

public sealed class __FEATURE__Handler
{
    public ValueTask<__FEATURE__Outcome> Handle(__FEATURE__Command request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Require operation-specific authorization, input validation and domain rules before any write.
        throw new RequestAccessDeniedException();
    }
}
