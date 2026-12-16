using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Contacts.Contracts;
using OpenNexus.Modules.Contacts.Permissions;
using OpenNexus.Platform.Core.Contracts;
using Wolverine;

namespace OpenNexus.Modules.Contacts.Features;

internal static class ContactEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("", async (IMessageBus bus, CancellationToken ct, int page = 1, int pageSize = 20, string? search = null,
            Guid? customerId = null, bool? isActive = null, string? customField = null, string? customValue = null) =>
            Results.Ok(await bus.InvokeAsync<PagedResult<ContactResponse>>(new ListContactsQuery(page, pageSize, search, customerId, isActive, customField, customValue), ct)))
            .WithName("ListContacts").RequireAuthorization(ContactPermissions.Read).Produces<PagedResult<ContactResponse>>().ProducesValidationProblem();
        group.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<ContactResponse?>(new GetContactQuery(id), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("GetContact").RequireAuthorization(ContactPermissions.Read).Produces<ContactResponse>().Produces(404);
        group.MapPost("", async (ContactInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<ContactResponse>(new CreateContactCommand(input), ct);
            return Results.Created($"/api/contacts/{result.Id}", result);
        }).WithName("CreateContact").RequireAuthorization(ContactPermissions.Create).Produces<ContactResponse>(201).ProducesValidationProblem();
        group.MapPut("/{id:guid}", async (Guid id, UpdateContactInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<ContactResponse?>(new UpdateContactCommand(id, input), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("UpdateContact").RequireAuthorization(ContactPermissions.Update).Produces<ContactResponse>().ProducesValidationProblem().Produces(404).Produces(409);
        group.MapPut("/{id:guid}/basic-details", async (Guid id, UpdateContactBasicDetailsInput input, IMessageBus bus, CancellationToken ct) =>
        {
            var result = await bus.InvokeAsync<ContactResponse?>(new UpdateContactCommand(id, input.ToInput(), BasicDetailsOnly: true), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).WithName("UpdateContactBasicDetails").RequireAuthorization(ContactPermissions.Update)
            .WithDescription("Edit basic details only. Send isActive and expectedVersion. Omit customerId and customFields to preserve them.")
            .Produces<ContactResponse>().ProducesValidationProblem().Produces(401).Produces(403).Produces(404).Produces(409);
        group.MapDelete("/{id:guid}", async (Guid id, long expectedVersion, IMessageBus bus, CancellationToken ct) =>
            await bus.InvokeAsync<bool>(new DeleteContactCommand(id, expectedVersion), ct) ? Results.NoContent() : Results.NotFound())
            .WithName("DeleteContact").RequireAuthorization(ContactPermissions.Delete).Produces(204).Produces(404).Produces(409);
    }
}
