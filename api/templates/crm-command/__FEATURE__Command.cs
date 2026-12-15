using OpenNexus.Platform.Application;

namespace OpenNexus.Modules.__MODULE__.Features.__FEATURE__;

public sealed record __FEATURE__Input;

public sealed record __FEATURE__Command(__FEATURE__Input Input)
    : MembershipRequest<__FEATURE__Outcome>, IHasInput<__FEATURE__Input>;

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
