using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Integrations.Contracts;
using OpenNexus.Modules.Integrations.Permissions;
using OpenNexus.Platform.Core.Contracts;
using Wolverine;
namespace OpenNexus.Modules.Integrations.Features;

internal static class WebhookEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/webhooks").WithTags("Webhooks");
        group.AddEndpointFilter(async (context, next) => { context.HttpContext.Response.Headers.CacheControl = "no-store"; return await next(context); });
        group.MapGet("", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20) =>
            Results.Ok(await bus.InvokeAsync<PagedResult<WebhookResponse>>(new ListWebhooksQuery(page, pageSize), ct)))
            .RequireAuthorization(WebhookPermissions.Read).Produces<PagedResult<WebhookResponse>>().ProducesValidationProblem();
        group.MapGet("/event-types", async (IMessageBus bus, CancellationToken ct) =>
            Results.Ok(await bus.InvokeAsync<IReadOnlyList<WebhookEventTypeResponse>>(new GetWebhookEventTypesQuery(), ct)))
            .RequireAuthorization(WebhookPermissions.Read).Produces<IReadOnlyList<WebhookEventTypeResponse>>();
        group.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<WebhookResponse?>(new GetWebhookQuery(id), ct) is { } value ? Results.Ok(value) : Results.NotFound())
            .RequireAuthorization(WebhookPermissions.Read).Produces<WebhookResponse>().Produces(404);
        group.MapPost("", async (CreateWebhookInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<IssuedWebhookResponse>(new CreateWebhookCommand(input), ct);
            return Results.Created($"/api/webhooks/{result.Subscription.Id}", result);
        }).RequireAuthorization(WebhookPermissions.Manage).Produces<IssuedWebhookResponse>(201).ProducesValidationProblem().Produces(409);
        group.MapPut("/{id:guid}", async (Guid id, UpdateWebhookInput input, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<WebhookResponse?>(new UpdateWebhookCommand(id, input), ct) is { } value ? Results.Ok(value) : Results.NotFound())
            .RequireAuthorization(WebhookPermissions.Manage).Produces<WebhookResponse>().ProducesValidationProblem().Produces(404).Produces(409);
        group.MapPost("/{id:guid}/rotate", async (Guid id, WebhookVersionInput input, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<IssuedWebhookResponse?>(new RotateWebhookCommand(id, input), ct) is { } value ? Results.Ok(value) : Results.NotFound())
            .RequireAuthorization(WebhookPermissions.Manage).Produces<IssuedWebhookResponse>().ProducesValidationProblem().Produces(404).Produces(409);
        group.MapGet("/deliveries", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20, Guid? subscriptionId = null, string? state = null) =>
            Results.Ok(await bus.InvokeAsync<PagedResult<WebhookDeliveryResponse>>(new ListWebhookDeliveriesQuery(page, pageSize, subscriptionId, state), ct)))
            .RequireAuthorization(WebhookPermissions.Read).Produces<PagedResult<WebhookDeliveryResponse>>().ProducesValidationProblem();
        group.MapGet("/deliveries/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<WebhookDeliveryDetail?>(new GetWebhookDeliveryQuery(id), ct) is { } value ? Results.Ok(value) : Results.NotFound())
            .RequireAuthorization(WebhookPermissions.Read).Produces<WebhookDeliveryDetail>().Produces(404);
        group.MapPost("/deliveries/{id:guid}/retry", async (Guid id, WebhookVersionInput input, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<WebhookDeliveryResponse?>(new RetryWebhookDeliveryCommand(id, input), ct) is { } value ? Results.Ok(value) : Results.NotFound())
            .RequireAuthorization(WebhookPermissions.Manage).Produces<WebhookDeliveryResponse>().ProducesValidationProblem().Produces(404).Produces(409);
    }
}
