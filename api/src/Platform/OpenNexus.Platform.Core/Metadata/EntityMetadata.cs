using System.Text.Json;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Platform.Core.Metadata;

public sealed record BuiltInFieldMetadata(string Key, string Label, string Type, bool Required = false,
    bool ReadOnly = false, IReadOnlyList<string>? Options = null, int? MaxLength = null, string? Format = null);

public sealed record EntityMetadata(string EntityType, string Module, string Label, string ReadPermission,
    IReadOnlyList<BuiltInFieldMetadata> Fields, IReadOnlyList<EntityOperationMetadata>? Operations = null);

public sealed class EntityMetadataRegistry
{
    public IReadOnlyList<EntityMetadata> Entities { get; }
    public EntityMetadataRegistry(IEnumerable<EntityMetadata> registrations, PermissionCatalog permissions)
    {
        var entities = registrations.Select(entity => entity with
        {
            Fields = Array.AsReadOnly(entity.Fields.Select(field => field with
            {
                Options = field.Options is null ? null : Array.AsReadOnly(field.Options.ToArray())
            }).ToArray()),
            Operations = Array.AsReadOnly((entity.Operations ?? []).Select(operation => operation with
            {
                RequiredPermissions = Copy(operation.RequiredPermissions),
                AllowedRecordStatuses = Copy(operation.AllowedRecordStatuses ?? []),
                InitialStatuses = Copy(operation.InitialStatuses ?? []),
                Transitions = Array.AsReadOnly((operation.Transitions ?? []).ToArray()),
                ConditionalPermissions = Array.AsReadOnly((operation.ConditionalPermissions ?? []).Select(condition =>
                    condition with { RequiredPermissions = Copy(condition.RequiredPermissions) }).ToArray()),
                Constraints = Copy(operation.Constraints ?? [])
            }).ToArray())
        }).OrderBy(entity => entity.EntityType, StringComparer.Ordinal).ToArray();
        if (entities.Select(entity => entity.EntityType).Distinct(StringComparer.Ordinal).Count() != entities.Length ||
            entities.Any(entity => entity.Fields.Select(field => field.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entity.Fields.Count))
            throw new InvalidOperationException("Entity metadata and built-in field keys must be unique.");
        foreach (var entity in entities)
        {
            if (!permissions.Contains(entity.ReadPermission))
                throw new InvalidOperationException("Entity read permissions must be registered.");
            var operations = entity.Operations!;
            if (operations.Select(o => o.Key).Distinct(StringComparer.Ordinal).Count() != operations.Count)
                throw new InvalidOperationException("Operation keys must be unique within an entity.");
            foreach (var operation in operations)
            {
                if (string.IsNullOrWhiteSpace(operation.Key) || operation.HttpMethod is not ("GET" or "POST" or "PUT" or "DELETE") ||
                    !operation.Route.StartsWith("/api/", StringComparison.Ordinal) ||
                    operation.ExpectedVersionLocation is not (null or "body.expectedVersion" or "query.expectedVersion") ||
                    operation.HttpMethod == "GET" && operation.ExpectedVersionLocation is not null)
                    throw new InvalidOperationException("Operation method, route or version declaration is invalid.");
                ValidatePermissions(operation.RequiredPermissions, permissions);
                foreach (var condition in operation.ConditionalPermissions!)
                {
                    if (string.IsNullOrWhiteSpace(condition.Condition)) throw new InvalidOperationException("Conditional permission requires a condition.");
                    ValidatePermissions(condition.RequiredPermissions, permissions);
                }
                var transitions = operation.Transitions!;
                if (transitions.Any(t => string.IsNullOrWhiteSpace(t.From) || string.IsNullOrWhiteSpace(t.To) || t.From == t.To) ||
                    transitions.Distinct().Count() != transitions.Count)
                    throw new InvalidOperationException("Transition declarations must be distinct changes between named states.");
            }
        }
        Entities = Array.AsReadOnly(entities);
    }
    private static IReadOnlyList<string> Copy(IEnumerable<string> values) => Array.AsReadOnly(values.ToArray());
    private static void ValidatePermissions(IReadOnlyList<string> values, PermissionCatalog permissions)
    {
        if (values.Count == 0 || values.Distinct(StringComparer.Ordinal).Count() != values.Count || values.Any(p => !permissions.Contains(p)))
            throw new InvalidOperationException("Operation permissions must be distinct registered names.");
    }
    public EntityMetadata? Find(string entityType) => Entities.SingleOrDefault(entity => entity.EntityType == entityType);
}

public sealed record CustomFieldMetadata(Guid Id, string Key, string Label, string Type, bool Required,
    string? Description, int DisplayOrder, int? MaxLength, decimal? Minimum, decimal? Maximum,
    IReadOnlyList<string> Options, bool CanWrite);

public interface ICustomFieldService
{
    Task<ICustomFieldSchema> LoadAsync(string entityType, CancellationToken cancellationToken);
}

public interface ICustomFieldSchema
{
    bool IsConfigured { get; }
    IReadOnlyList<CustomFieldMetadata> Fields { get; }
    JsonElement PrepareWrite(JsonElement? input, JsonElement? existing = null);
    JsonElement Read(JsonElement stored);
    JsonElement CreateScalarFilter(string key, string jsonValue);
}
