using Mediator;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Features.Profile;

public sealed record GetMeQuery : IdentityRequest<MeResponse>;
public sealed record UpdateProfileCommand(ProfileInput Input) : IdentityRequest<ProfileResponse>, IHasInput<ProfileInput>;

public sealed class GetMeHandler(DirectoryDbContext db, ICurrentUser user, ITenantContext tenant, IUserAccessService accessService)
    : IRequestHandler<GetMeQuery, MeResponse>
{
    public async ValueTask<MeResponse> Handle(GetMeQuery request, CancellationToken ct)
    {
        var identity = ExternalIdentity.From(user.Principal)!;
        var profile = await DirectoryOperations.FindUserAsync(db, identity, ct);
        var access = tenant.TenantId is { } id
            ? await accessService.GetAccessAsync(user.Principal, id, ct) : TenantAccess.Denied;
        return new MeResponse(new ProfileResponse(profile?.Id, identity.Issuer, identity.Subject,
            profile?.DisplayName ?? identity.Subject, profile?.Email), tenant.TenantId,
            access.IsActive, access.IsOwner, access.Permissions.Order(StringComparer.Ordinal).ToArray());
    }
}

public sealed class UpdateProfileHandler(DirectoryDbContext db, ICurrentUser user)
    : IRequestHandler<UpdateProfileCommand, ProfileResponse>
{
    public async ValueTask<ProfileResponse> Handle(UpdateProfileCommand request, CancellationToken ct)
    {
        var identity = ExternalIdentity.From(user.Principal)!;
        var profile = await DirectoryOperations.FindUserAsync(db, identity, ct);
        if (profile is null)
        {
            profile = UserProfile.Create(new UserIdentity(identity.Issuer, identity.Subject), request.Input.DisplayName);
            db.Users.Add(profile);
        }
        profile.UpdateProfile(request.Input.DisplayName, request.Input.Email);
        await db.SaveChangesAsync(ct);
        return new ProfileResponse(profile.Id, profile.Issuer, profile.Subject, profile.DisplayName, profile.Email);
    }
}
