using Wolverine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexus.Platform.Core.Contracts;

namespace OpenNexus.Modules.Metadata.Features;

internal static class MetadataEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var metadata = endpoints.MapGroup("/api/metadata/entities").WithTags("Metadata").RequireAuthorization();
        metadata.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        metadata.MapGet("", async (IMessageBus bus, CancellationToken ct) => Results.Ok(await bus.InvokeAsync<IReadOnlyList<EntitySummaryResponse>>(new ListEntitiesQuery(), ct)))
            .WithName("ListEntityMetadata").Produces<IReadOnlyList<EntitySummaryResponse>>();
        metadata.MapGet("/{entityType}", async (string entityType, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<EntityMetadataResponse?>(new GetEntityMetadataQuery(entityType), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("GetEntityMetadata").Produces<EntityMetadataResponse>().Produces(404);
        metadata.MapGet("/{entityType}/operations", async (string entityType, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<EntityOperationsResponse?>(new GetEntityOperationsQuery(entityType), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("GetEntityOperations").Produces<EntityOperationsResponse>().Produces(404).Produces(401).Produces(403).ProducesValidationProblem();

        var definitions = endpoints.MapGroup("/api/custom-field-definitions").WithTags("Custom field definitions");
        definitions.MapGet("", async (string entityType, IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20, bool includeArchived = false) =>
            Results.Ok(await bus.InvokeAsync<PagedResult<FieldDefinitionResponse>>(new ListFieldsQuery(entityType, page, pageSize, includeArchived), ct)))
            .WithName("ListCustomFieldDefinitions").RequireAuthorization(MetadataPermissions.Read)
            .Produces<PagedResult<FieldDefinitionResponse>>().ProducesValidationProblem();
        definitions.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<FieldDefinitionResponse?>(new GetFieldQuery(id), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("GetCustomFieldDefinition").RequireAuthorization(MetadataPermissions.Read).Produces<FieldDefinitionResponse>().Produces(404);
        definitions.MapPost("", async (CreateFieldInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<FieldDefinitionResponse>(new CreateFieldCommand(input), ct);
            return Results.Created($"/api/custom-field-definitions/{result.Id}", result);
        }).WithName("CreateCustomFieldDefinition").RequireAuthorization(MetadataPermissions.Create)
            .Produces<FieldDefinitionResponse>(201).ProducesValidationProblem().Produces(409);
        definitions.MapPut("/{id:guid}", async (Guid id, UpdateFieldInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<FieldDefinitionResponse?>(new UpdateFieldCommand(id, input), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("UpdateCustomFieldDefinition").RequireAuthorization(MetadataPermissions.Update)
            .Produces<FieldDefinitionResponse>().ProducesValidationProblem().Produces(404).Produces(409);
        definitions.MapDelete("/{id:guid}", async (Guid id, long expectedVersion, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<bool>(new ArchiveFieldCommand(id, expectedVersion), ct) ? Results.NoContent() : Results.NotFound())
            .WithName("ArchiveCustomFieldDefinition").RequireAuthorization(MetadataPermissions.Delete)
            .Produces(204).Produces(404).Produces(409);
    }
}
