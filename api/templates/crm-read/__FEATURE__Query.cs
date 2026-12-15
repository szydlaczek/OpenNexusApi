using OpenNexus.Platform.Application;

namespace OpenNexus.Modules.__MODULE__.Features.__FEATURE__;

public sealed record __FEATURE__Query : MembershipRequest<__FEATURE__Response>;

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
