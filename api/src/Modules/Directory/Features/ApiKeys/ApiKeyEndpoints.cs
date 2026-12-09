using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Platform.Core.Contracts;
using Wolverine;

namespace OpenNexus.Modules.Directory.Features.ApiKeys;

internal static class ApiKeyEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/api-keys").WithTags("API keys");
        group.AddEndpointFilter(async (context, next) => { context.HttpContext.Response.Headers.CacheControl = "no-store"; return await next(context); });
        group.MapGet("", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20) =>
            Results.Ok(await bus.InvokeAsync<PagedResult<ApiKeyResponse>>(new ListApiKeysQuery(page, pageSize), ct)))
            .RequireAuthorization(DirectoryPermissions.ApiKeysRead).Produces<PagedResult<ApiKeyResponse>>().ProducesValidationProblem();
        group.MapGet("/permissions", async (IMessageBus bus, CancellationToken ct) =>
            Results.Ok(await bus.InvokeAsync<IReadOnlyList<string>>(new GetApiKeyPermissionsQuery(), ct)))
            .RequireAuthorization(DirectoryPermissions.ApiKeysRead).Produces<IReadOnlyList<string>>();
        group.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<ApiKeyResponse?>(new GetApiKeyQuery(id), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(DirectoryPermissions.ApiKeysRead).Produces<ApiKeyResponse>().Produces(404);
        group.MapPost("", async (CreateApiKeyInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<IssuedApiKeyResponse>(new CreateApiKeyCommand(input), ct);
            return Results.Created($"/api/api-keys/{result.Key.Id}", result);
        }).RequireAuthorization(DirectoryPermissions.ApiKeysManage).Produces<IssuedApiKeyResponse>(201).ProducesValidationProblem().Produces(409);
        group.MapPut("/{id:guid}", async (Guid id, UpdateApiKeyInput input, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<ApiKeyResponse?>(new UpdateApiKeyCommand(id, input), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(DirectoryPermissions.ApiKeysManage).Produces<ApiKeyResponse>().ProducesValidationProblem().Produces(404).Produces(409);
        group.MapPost("/{id:guid}/rotate", async (Guid id, RotateApiKeyInput input, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<IssuedApiKeyResponse?>(new RotateApiKeyCommand(id, input), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(DirectoryPermissions.ApiKeysManage).Produces<IssuedApiKeyResponse>().ProducesValidationProblem().Produces(404).Produces(409);
        group.MapPost("/{id:guid}/revoke", async (Guid id, RevokeApiKeyInput input, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<ApiKeyResponse?>(new RevokeApiKeyCommand(id, input), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(DirectoryPermissions.ApiKeysManage).Produces<ApiKeyResponse>().ProducesValidationProblem().Produces(404).Produces(409);
    }
}
