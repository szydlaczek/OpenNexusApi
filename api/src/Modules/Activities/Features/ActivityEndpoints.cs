using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Activities.Contracts;
using OpenNexus.Modules.Activities.Permissions;
using OpenNexus.Platform.Core.Contracts;
using Wolverine;

namespace OpenNexus.Modules.Activities.Features;

internal static class ActivityEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ActivitySearchEndpoint.Map(group);
        group.MapGet("", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20, string? search = null,
            string? kind = null, string? status = null, Guid? customerId = null, Guid? contactId = null, DateTimeOffset? dueBefore = null,
            string? customField = null, string? customValue = null) =>
            Results.Ok(await bus.InvokeAsync<PagedResult<ActivityResponse>>(new ListActivitiesQuery(page, pageSize, search, kind, status,
                customerId, contactId, dueBefore, customField, customValue), ct)))
            .WithName("ListActivities").RequireAuthorization(ActivityPermissions.Read).Produces<PagedResult<ActivityResponse>>().ProducesValidationProblem();
        group.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<ActivityResponse?>(new GetActivityQuery(id), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("GetActivity").RequireAuthorization(ActivityPermissions.Read).Produces<ActivityResponse>().Produces(404);
        group.MapPost("", async (ActivityInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<ActivityResponse>(new CreateActivityCommand(input), ct);
            return Results.Created($"/api/activities/{result.Id}", result);
        }).WithName("CreateActivity").RequireAuthorization(ActivityPermissions.Create).Produces<ActivityResponse>(201).ProducesValidationProblem();
        group.MapPut("/{id:guid}", async (Guid id, UpdateActivityInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<ActivityResponse?>(new UpdateActivityCommand(id, input), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("UpdateActivity").RequireAuthorization(ActivityPermissions.Update).Produces<ActivityResponse>().ProducesValidationProblem().Produces(404).Produces(409);
        group.MapPut("/{id:guid}/basic-details", async (Guid id, UpdateActivityBasicDetailsInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<ActivityResponse?>(new UpdateActivityBasicDetailsCommand(id, input), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("UpdateActivityBasicDetails").RequireAuthorization(ActivityPermissions.Update)
            .WithDescription("Send only subject, description, dueAt and positive expectedVersion. All four are required. " +
                "Use null to clear description or dueAt. Preserves kind, status, schedule start/end, links and Custom Fields.")
            .Produces<ActivityResponse>().ProducesValidationProblem().Produces(401).Produces(403).Produces(404).Produces(409);
        group.MapPost("/{id:guid}/complete", async (Guid id, CompleteActivityInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<ActivityResponse?>(new CompleteActivityCommand(id, input.ExpectedVersion), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("CompleteActivityTask").RequireAuthorization(ActivityPermissions.Update)
            .WithDescription("Complete a Planned or InProgress Task. Supply only a positive expectedVersion. A stale version, another kind or a terminal status returns 409.")
            .Produces<ActivityResponse>().ProducesValidationProblem().Produces(401).Produces(403).Produces(404).Produces(409);
        group.MapPost("/{id:guid}/reopen", async (Guid id, ReopenActivityInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<ActivityResponse?>(new ReopenActivityCommand(id, input.ExpectedVersion), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("ReopenActivityTask").RequireAuthorization(ActivityPermissions.Update)
            .WithDescription("Reopen only a Completed Task to Planned and clear completedAt. Supply only a positive expectedVersion. A stale version, another kind or any other status returns 409.")
            .Produces<ActivityResponse>().ProducesValidationProblem().Produces(401).Produces(403).Produces(404).Produces(409);
        group.MapDelete("/{id:guid}", async (Guid id, long expectedVersion, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<bool>(new DeleteActivityCommand(id, expectedVersion), ct) ? Results.NoContent() : Results.NotFound())
            .WithName("DeleteActivity").RequireAuthorization(ActivityPermissions.Delete).Produces(204).Produces(404).Produces(409);
    }
}
