using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenNexus.Modules.Activities.Contracts;
using OpenNexus.Modules.Activities.Permissions;
using OpenNexus.Platform.Core.Contracts;
using Wolverine;

namespace OpenNexus.Modules.Activities.Features;

internal static class ActivitySearchEndpoint
{
    private const int MaxBytes = 2048;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public sealed record ActivitySearchInput([property: MaxLength(200)] string? Search = null,
        [property: Range(1, 1_000_000)] int Page = 1, [property: Range(1, 100)] int PageSize = 20,
        string? Kind = null, string? Status = null, DateTimeOffset? DueBefore = null);

    public static void Map(RouteGroupBuilder group) =>
        group.MapPost("/search", Search).WithName("SearchActivities").RequireAuthorization(ActivityPermissions.Read)
            .WithSummary("Read the global activity list using JSON filters.")
            .WithDescription("No query parameters. UTF-8 JSON up to 2048 bytes. Literal subject or description search, " +
                "inclusive dueBefore. Same ordering and total as GET. Page defaults to 1 and pageSize to 20.")
            .Accepts<ActivitySearchInput>("application/json").Produces<PagedResult<ActivityResponse>>()
            .ProducesValidationProblem().Produces(401).Produces(403).Produces(413).Produces(415);

    private static async Task<IResult> Search(HttpContext http, IMessageBus bus, CancellationToken ct)
    {
        http.Response.OnStarting(() =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });
        if (http.Request.QueryString.HasValue) return Results.BadRequest();
        if (http.Request.ContentLength > MaxBytes) return Results.StatusCode(413);

        // Bound streamed input too and keep parser diagnostics out of responses and logs.
        var buffer = new byte[MaxBytes + 1];
        var length = await http.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
        if (length > MaxBytes) return Results.StatusCode(413);
        ActivitySearchInput? input;
        try { input = JsonSerializer.Deserialize<ActivitySearchInput>(buffer.AsSpan(0, length), Json); }
        catch (JsonException) { input = null; }
        if (input is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["Invalid activity search body."] });

        var query = new ListActivitiesQuery(input.Page, input.PageSize, input.Search, input.Kind, input.Status, DueBefore: input.DueBefore);
        return Results.Ok(await bus.InvokeAsync<PagedResult<ActivityResponse>>(query, ct));
    }
}
