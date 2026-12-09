using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Sales.Contracts;
using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Modules.Sales.Features.Documents;
using OpenNexus.Modules.Sales.Features.Opportunities;
using OpenNexus.Modules.Sales.Features.Pipelines;
using OpenNexus.Modules.Sales.Permissions;
using OpenNexus.Platform.Core.Contracts;
using Wolverine;

namespace OpenNexus.Modules.Sales.Features;

internal static class SalesEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var sales = endpoints.MapGroup("/api/sales").WithTags("Sales");
        var pipelines = sales.MapGroup("/pipelines");
        pipelines.MapGet("", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20, string? search = null, bool? isActive = null) =>
            Results.Ok(await bus.InvokeAsync<PagedResult<PipelineResponse>>(new ListPipelinesQuery(page, pageSize, search, isActive), ct)))
            .RequireAuthorization(SalesPermissions.PipelinesRead).Produces<PagedResult<PipelineResponse>>().ProducesValidationProblem().Produces(401).Produces(403);
        pipelines.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<PipelineResponse?>(new GetPipelineQuery(id), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(SalesPermissions.PipelinesRead).Produces<PipelineResponse>().Produces(404).Produces(401).Produces(403);
        pipelines.MapPost("", async (PipelineInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<PipelineResponse>(new CreatePipelineCommand(input), ct);
            return Results.Created($"/api/sales/pipelines/{result.Id}", result);
        }).RequireAuthorization(SalesPermissions.PipelinesCreate).Produces<PipelineResponse>(201).Produces(409).ProducesValidationProblem().Produces(401).Produces(403);
        pipelines.MapPut("/{id:guid}", async (Guid id, UpdatePipelineInput input, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<PipelineResponse?>(new UpdatePipelineCommand(id, input), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(SalesPermissions.PipelinesUpdate).Produces<PipelineResponse>().Produces(404).Produces(409).ProducesValidationProblem().Produces(401).Produces(403);
        pipelines.MapDelete("/{id:guid}", async (Guid id, long expectedVersion, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<bool>(new DeletePipelineCommand(id, expectedVersion), ct) ? Results.NoContent() : Results.NotFound())
            .RequireAuthorization(SalesPermissions.PipelinesDelete).Produces(204).Produces(404).Produces(409).ProducesValidationProblem().Produces(401).Produces(403);

        var opportunities = sales.MapGroup("/opportunities");
        opportunities.MapGet("", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20, string? search = null,
            Guid? pipelineId = null, Guid? stageId = null, string? status = null, Guid? customerId = null, string? currency = null, Guid? contactId = null,
            string? customField = null, string? customValue = null) =>
            Results.Ok(await bus.InvokeAsync<PagedResult<OpportunityResponse>>(new ListOpportunitiesQuery(page, pageSize, search, pipelineId,
                stageId, status, customerId, currency, customField, customValue, contactId), ct))).RequireAuthorization(SalesPermissions.OpportunitiesRead).Produces<PagedResult<OpportunityResponse>>().ProducesValidationProblem().Produces(401).Produces(403);
        opportunities.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<OpportunityResponse?>(new GetOpportunityQuery(id), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(SalesPermissions.OpportunitiesRead).Produces<OpportunityResponse>().Produces(404).Produces(401).Produces(403);
        opportunities.MapPost("", async (OpportunityInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<OpportunityResponse>(new CreateOpportunityCommand(input), ct);
            return Results.Created($"/api/sales/opportunities/{result.Id}", result);
        }).RequireAuthorization(SalesPermissions.OpportunitiesCreate).Produces<OpportunityResponse>(201).Produces(409).ProducesValidationProblem().Produces(401).Produces(403);
        opportunities.MapPut("/{id:guid}", async (Guid id, UpdateOpportunityInput input, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<OpportunityResponse?>(new UpdateOpportunityCommand(id, input), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(SalesPermissions.OpportunitiesUpdate).Produces<OpportunityResponse>().Produces(404).Produces(409).ProducesValidationProblem().Produces(401).Produces(403);
        opportunities.MapPost("/{id:guid}/status", async (Guid id, StatusInput input, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<OpportunityResponse?>(new OpportunityStatusCommand(id, input), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(SalesPermissions.OpportunitiesUpdate).Produces<OpportunityResponse>().Produces(404).Produces(409).ProducesValidationProblem().Produces(401).Produces(403);
        opportunities.MapDelete("/{id:guid}", async (Guid id, long expectedVersion, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<bool>(new DeleteOpportunityCommand(id, expectedVersion), ct) ? Results.NoContent() : Results.NotFound())
            .RequireAuthorization(SalesPermissions.OpportunitiesDelete).Produces(204).Produces(404).Produces(409).ProducesValidationProblem().Produces(401).Produces(403);
        MapDocuments(sales, DocumentKind.Quote, "/quotes");
        MapDocuments(sales, DocumentKind.Order, "/orders");
        sales.MapPost("/quotes/{id:guid}/convert", async (Guid id, ConvertQuoteInput input, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<DocumentResponse?>(new ConvertQuoteCommand(id, input), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(SalesPermissions.QuotesConvert).Produces<DocumentResponse>().Produces(404).Produces(409).ProducesValidationProblem().Produces(401).Produces(403);
    }
    private static void MapDocuments(RouteGroupBuilder sales, DocumentKind kind, string path)
    {
        var group = sales.MapGroup(path);
        group.MapGet("", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20, string? search = null,
            string? status = null, Guid? customerId = null, Guid? opportunityId = null, string? customField = null, string? customValue = null) =>
            Results.Ok(await bus.InvokeAsync<PagedResult<DocumentResponse>>(new ListDocumentsQuery(kind, page, pageSize, search, status,
                customerId, opportunityId, customField, customValue), ct))).RequireAuthorization(SalesPermissions.Document(kind, "read")).Produces<PagedResult<DocumentResponse>>().ProducesValidationProblem().Produces(401).Produces(403);
        group.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<DocumentResponse?>(new GetDocumentQuery(kind, id), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(SalesPermissions.Document(kind, "read")).Produces<DocumentResponse>().Produces(404).Produces(401).Produces(403);
        group.MapPost("", async (DocumentInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<DocumentResponse>(new CreateDocumentCommand(kind, input), ct);
            return Results.Created($"/api/sales{path}/{result.Id}", result);
        }).RequireAuthorization(SalesPermissions.Document(kind, "create")).Produces<DocumentResponse>(201).Produces(409).ProducesValidationProblem().Produces(401).Produces(403);
        group.MapPut("/{id:guid}", async (Guid id, UpdateDocumentInput input, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<DocumentResponse?>(new UpdateDocumentCommand(kind, id, input), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(SalesPermissions.Document(kind, "update")).Produces<DocumentResponse>().Produces(404).Produces(409).ProducesValidationProblem().Produces(401).Produces(403);
        group.MapPost("/{id:guid}/status", async (Guid id, StatusInput input, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<DocumentResponse?>(new DocumentStatusCommand(kind, id, input), ct) is { } result ? Results.Ok(result) : Results.NotFound())
            .RequireAuthorization(SalesPermissions.Document(kind, "update")).Produces<DocumentResponse>().Produces(404).Produces(409).ProducesValidationProblem().Produces(401).Produces(403);
        group.MapDelete("/{id:guid}", async (Guid id, long expectedVersion, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<bool>(new DeleteDocumentCommand(kind, id, expectedVersion), ct) ? Results.NoContent() : Results.NotFound())
            .RequireAuthorization(SalesPermissions.Document(kind, "delete")).Produces(204).Produces(404).Produces(409).ProducesValidationProblem().Produces(401).Produces(403);
    }
}
