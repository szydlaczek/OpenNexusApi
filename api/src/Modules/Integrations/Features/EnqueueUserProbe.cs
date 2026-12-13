using FluentValidation;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Integrations.Features;

// Only the test host registers this permission. Neither the kind nor the authorization policy is caller-selected.
public sealed record EnqueueUserProbeCommand(Guid Reference) : HumanPermissionRequest<Guid>(UserProbeAccess.Permission);

internal sealed class EnqueueUserProbeValidator : AbstractValidator<EnqueueUserProbeCommand>
{
    public EnqueueUserProbeValidator() => RuleFor(c => c.Reference).NotEmpty();
}

public sealed class EnqueueUserProbeHandler(IntegrationsDbContext db, ICurrentUser user,
    IMembershipAccessReader reader, TimeProvider clock)
{
    public async Task<Guid> Handle(EnqueueUserProbeCommand command, CancellationToken ct)
    {
        var principal = user.Principal;
        if (ApiKeyPrincipal.IsMachine(principal) || ExternalIdentity.From(principal) is not { } actor ||
            principal.FindAll(PlatformClaims.TenantId).ToArray() is not [var claim] ||
            !Guid.TryParse(claim.Value, out var tenantId) || tenantId == Guid.Empty || tenantId != db.JobTenantId ||
            !await UserProbeAccess.AllowedAsync(reader, tenantId, actor.Issuer, actor.Subject, ct))
            throw new RequestAccessDeniedException();

        var job = IntegrationJob.ScheduleUserProbe(tenantId, new(command.Reference), actor.Issuer, actor.Subject,
            clock.GetUtcNow());
        return await IntegrationJobQueue.PersistUserProbeAsync(db, job, ct);
    }
}
