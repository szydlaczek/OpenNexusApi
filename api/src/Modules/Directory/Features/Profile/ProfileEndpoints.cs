using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Features.Profile;

internal static class ProfileEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/me", GetAsync).WithTags("Directory").WithName("GetMe")
            .RequireAuthorization(SecurityPolicies.AuthenticatedIdentity).Produces<MeResponse>();
        endpoints.MapPut("/api/me", PutAsync).WithTags("Directory").WithName("UpdateMe")
            .RequireAuthorization(SecurityPolicies.AuthenticatedIdentity).AddEndpointFilter<ValidationFilter<ProfileInput>>()
            .Produces<ProfileResponse>().ProducesValidationProblem();
    }

    private static async Task<IResult> GetAsync(ClaimsPrincipal user, DirectoryDbContext db,
        ITenantContext tenant, IUserAccessService accessService, CancellationToken cancellationToken)
    {
        var identity = ExternalIdentity.From(user)!;
        var profile = await DirectoryOperations.FindUserAsync(db, identity, cancellationToken);
        var access = tenant.TenantId is { } id
            ? await accessService.GetAccessAsync(user, id, cancellationToken) : TenantAccess.Denied;
        return Results.Ok(new MeResponse(ToResponse(identity, profile), tenant.TenantId,
            access.IsActive, access.IsOwner, access.Permissions.Order(StringComparer.Ordinal).ToArray()));
    }

    private static async Task<IResult> PutAsync(ProfileInput input, ClaimsPrincipal user,
        DirectoryDbContext db, CancellationToken cancellationToken)
    {
        var identity = ExternalIdentity.From(user)!;
        var profile = await DirectoryOperations.FindUserAsync(db, identity, cancellationToken);
        if (profile is null)
        {
            profile = new UserProfile { Issuer = identity.Issuer, Subject = identity.Subject };
            db.Users.Add(profile);
        }
        profile.DisplayName = input.DisplayName.Trim();
        profile.Email = string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim();
        profile.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(ToResponse(identity, profile));
    }

    private static ProfileResponse ToResponse(ExternalIdentity identity, UserProfile? profile) => new(
        profile?.Id, identity.Issuer, identity.Subject, profile?.DisplayName ?? identity.Subject, profile?.Email);
}
