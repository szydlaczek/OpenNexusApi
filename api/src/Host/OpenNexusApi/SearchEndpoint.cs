using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenNexus.Platform.Core.Security;
using Wolverine;

namespace OpenNexusApi;

internal static class SearchEndpoint
{
    private const int MaxBytes = 8192;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public sealed record SearchInput(string Term, [property: Range(1, 50)] int Limit = 20,
        [property: MaxLength(1024)] string? Cursor = null);
    public sealed record SearchResponse(IReadOnlyList<SearchHit> Items, string? NextCursor);

    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/api/search", Search)
            .RequireAuthorization(SecurityPolicies.AuthenticatedIdentity)
            .WithName("SearchNames").WithTags("Search")
            .WithSummary("Search readable Customer and Contact names with a human bearer token.")
            .WithDescription("JSON body up to 8192 bytes. Use 2–100 characters after trimming, case-sensitive. " +
                "Limit defaults to 20. Repeat the same term and limit with nextCursor until null. No totals.")
            .Accepts<SearchInput>("application/json").Produces<SearchResponse>()
            .ProducesValidationProblem().Produces(401).Produces(403).Produces(413).Produces(415).ProducesProblem(504);

    private static async Task<IResult> Search(HttpContext http, IMessageBus bus, CancellationToken ct)
    {
        http.Response.OnStarting(() =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            // Bound streamed bodies too. Keep parser errors and the raw JSON out of diagnostics.
            if (http.Request.ContentLength > MaxBytes) return Results.StatusCode(413);
            var buffer = new byte[MaxBytes + 1];
            var length = await http.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, deadline.Token);
            if (length > MaxBytes) return Results.StatusCode(413);
            SearchInput? input;
            try { input = JsonSerializer.Deserialize<SearchInput>(buffer.AsSpan(0, length), Json); }
            catch (JsonException) { input = null; }
            if (input is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["Invalid search body."] });

            var page = await bus.InvokeAsync<SearchPage>(
                new SearchQuery(input.Term, input.Limit, input.Cursor, IncludeTotal: false), deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            return Results.Ok(new SearchResponse(page.Items, page.NextCursor));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Results.Problem(statusCode: 504, title: "Search timed out.");
        }
    }
}
