using Mediator;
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
        metadata.MapGet("", async (ISender sender, CancellationToken ct) => Results.Ok(await sender.Send(new ListEntitiesQuery(), ct)))
            .WithName("ListEntityMetadata").Produces<IReadOnlyList<EntitySummaryResponse>>();
        metadata.MapGet("/{entityType}", async (string entityType, ISender sender, CancellationToken ct) =>
        {
            var result = await sender.Send(new GetEntityMetadataQuery(entityType), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("GetEntityMetadata").Produces<EntityMetadataResponse>().Produces(404);

        var definitions = endpoints.MapGroup("/api/custom-field-definitions").WithTags("Custom field definitions");
        definitions.MapGet("", async (string entityType, ISender sender, CancellationToken ct, int page = 1, int pageSize = 20, bool includeArchived = false) =>
            Results.Ok(await sender.Send(new ListFieldsQuery(entityType, page, pageSize, includeArchived), ct)))
            .WithName("ListCustomFieldDefinitions").RequireAuthorization(MetadataPermissions.Read)
            .Produces<PagedResult<FieldDefinitionResponse>>().ProducesValidationProblem();
        definitions.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
        {
            var result = await sender.Send(new GetFieldQuery(id), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("GetCustomFieldDefinition").RequireAuthorization(MetadataPermissions.Read).Produces<FieldDefinitionResponse>().Produces(404);
        definitions.MapPost("", async (CreateFieldInput input, ISender sender, CancellationToken ct) =>
        {
            var result = await sender.Send(new CreateFieldCommand(input), ct);
            return Results.Created($"/api/custom-field-definitions/{result.Id}", result);
        }).WithName("CreateCustomFieldDefinition").RequireAuthorization(MetadataPermissions.Create)
            .Produces<FieldDefinitionResponse>(201).ProducesValidationProblem().Produces(409);
        definitions.MapPut("/{id:guid}", async (Guid id, UpdateFieldInput input, ISender sender, CancellationToken ct) =>
        {
            var result = await sender.Send(new UpdateFieldCommand(id, input), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("UpdateCustomFieldDefinition").RequireAuthorization(MetadataPermissions.Update)
            .Produces<FieldDefinitionResponse>().ProducesValidationProblem().Produces(404).Produces(409);
        definitions.MapDelete("/{id:guid}", async (Guid id, long expectedVersion, ISender sender, CancellationToken ct) =>
            await sender.Send(new ArchiveFieldCommand(id, expectedVersion), ct) ? Results.NoContent() : Results.NotFound())
            .WithName("ArchiveCustomFieldDefinition").RequireAuthorization(MetadataPermissions.Delete)
            .Produces(204).Produces(404).Produces(409);
    }
}
