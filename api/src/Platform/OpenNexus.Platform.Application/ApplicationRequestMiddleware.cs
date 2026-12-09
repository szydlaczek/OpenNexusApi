using FluentValidation;
using FluentValidation.Results;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Platform.Application;

// Closed once per message type by ApplicationRequestPolicy during Wolverine startup.
public static class ApplicationRequestMiddleware<TMessage> where TMessage : IApplicationRequest
{
    public static async Task BeforeAsync(TMessage message, ICurrentUser user, ITenantContext tenant,
        IUserAccessService accessService, IEnumerable<IValidator<TMessage>> validators, CancellationToken cancellationToken)
    {
        if (ExternalIdentity.From(user.Principal) is null) throw new AuthenticationRequiredException();
        if (message.Access.RequiresHumanIdentity && ApiKeyPrincipal.IsMachine(user.Principal)) throw new RequestAccessDeniedException();
        if (message.Access.RequiresActiveMembership)
        {
            if (tenant.TenantId is not { } tenantId) throw new RequestAccessDeniedException();
            var access = await accessService.GetAccessAsync(user.Principal, tenantId, cancellationToken);
            if (!access.IsActive || message.Access.Permission is { } permission && !access.Permissions.Contains(permission))
                throw new RequestAccessDeniedException();
        }

        // Authorization precedes validation. Scoped EF-dependent validators run sequentially.
        var errors = new List<ValidationFailure>();
        foreach (var validator in validators)
        {
            var result = await validator.ValidateAsync(message, cancellationToken);
            errors.AddRange(result.Errors);
        }
        if (errors.Count != 0) throw new ValidationException(errors);
    }
}
