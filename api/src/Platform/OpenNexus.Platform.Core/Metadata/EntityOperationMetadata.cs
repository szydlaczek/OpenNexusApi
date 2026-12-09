namespace OpenNexus.Platform.Core.Metadata;

public sealed record OperationTransitionMetadata(string From, string To);
public sealed record ConditionalOperationPermission(string Condition, IReadOnlyList<string> RequiredPermissions);
public sealed record EntityOperationMetadata(
    string Key, string HttpMethod, string Route, IReadOnlyList<string> RequiredPermissions,
    string? ExpectedVersionLocation = null, IReadOnlyList<string>? AllowedRecordStatuses = null,
    IReadOnlyList<string>? InitialStatuses = null, IReadOnlyList<OperationTransitionMetadata>? Transitions = null,
    IReadOnlyList<ConditionalOperationPermission>? ConditionalPermissions = null, IReadOnlyList<string>? Constraints = null);

public static class EntityOperationDefinitions
{
    // Callers supply explicit module routes and grants; this does not implement CRUD or infer permissions.
    public static IReadOnlyList<EntityOperationMetadata> Crud(string route, string read, string create, string update, string delete) =>
    [
        new("list", "GET", route, [read]),
        new("get", "GET", route + "/{id}", [read]),
        new("create", "POST", route, [create], Constraints: ["custom-fields"]),
        new("update", "PUT", route + "/{id}", [update], "body.expectedVersion", Constraints: ["custom-fields"]),
        new("delete", "DELETE", route + "/{id}", [delete], "query.expectedVersion")
    ];
}
