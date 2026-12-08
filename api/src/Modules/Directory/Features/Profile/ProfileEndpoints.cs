using Wolverine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Features.Profile;

internal static class ProfileEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/me", async (IMessageBus bus, CancellationToken ct) => Results.Ok(await bus.InvokeAsync<MeResponse>(new GetMeQuery(), ct)))
            .WithTags("Directory").WithName("GetMe").RequireAuthorization(SecurityPolicies.AuthenticatedIdentity).Produces<MeResponse>();
        endpoints.MapPut("/api/me", async (ProfileInput input, IMessageBus bus, CancellationToken ct) =>
                Results.Ok(await bus.InvokeAsync<ProfileResponse>(new UpdateProfileCommand(input), ct)))
            .WithTags("Directory").WithName("UpdateMe").RequireAuthorization(SecurityPolicies.AuthenticatedIdentity)
            .Produces<ProfileResponse>().ProducesValidationProblem().Produces(409);
    }
}
