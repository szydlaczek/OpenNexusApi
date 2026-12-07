using Mediator;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Platform.Application;

public sealed class AuthorizationBehavior<TMessage, TResponse>(ICurrentUser user, ITenantContext tenant,
    IUserAccessService accessService) : IPipelineBehavior<TMessage, TResponse> where TMessage : IMessage
{
    public async ValueTask<TResponse> Handle(TMessage message, MessageHandlerDelegate<TMessage, TResponse> next,
        CancellationToken cancellationToken)
    {
        if (message is not IApplicationRequest<TResponse> request)
            throw new InvalidOperationException("Application requests must declare their access requirements.");
        if (ExternalIdentity.From(user.Principal) is null) throw new AuthenticationRequiredException();
        if (request.Access.RequiresActiveMembership)
        {
            if (tenant.TenantId is not { } tenantId) throw new RequestAccessDeniedException();
            var access = await accessService.GetAccessAsync(user.Principal, tenantId, cancellationToken);
            if (!access.IsActive || request.Access.Permission is { } permission && !access.Permissions.Contains(permission))
                throw new RequestAccessDeniedException();
        }
        return await next(message, cancellationToken);
    }
}
