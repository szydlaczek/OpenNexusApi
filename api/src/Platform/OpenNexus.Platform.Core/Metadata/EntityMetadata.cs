using System.Text.Json;

namespace OpenNexus.Platform.Core.Metadata;

public sealed record BuiltInFieldMetadata(string Key, string Label, string Type, bool Required = false,
    bool ReadOnly = false, IReadOnlyList<string>? Options = null, int? MaxLength = null, string? Format = null);

public sealed record EntityMetadata(string EntityType, string Module, string Label, string ReadPermission,
    IReadOnlyList<BuiltInFieldMetadata> Fields);

public sealed class EntityMetadataRegistry
{
    public IReadOnlyList<EntityMetadata> Entities { get; }
    public EntityMetadataRegistry(IEnumerable<EntityMetadata> registrations)
    {
        var entities = registrations.Select(entity => entity with
        {
            Fields = Array.AsReadOnly(entity.Fields.Select(field => field with
            {
                Options = field.Options is null ? null : Array.AsReadOnly(field.Options.ToArray())
            }).ToArray())
        }).OrderBy(entity => entity.EntityType, StringComparer.Ordinal).ToArray();
        if (entities.Select(entity => entity.EntityType).Distinct(StringComparer.Ordinal).Count() != entities.Length ||
            entities.Any(entity => entity.Fields.Select(field => field.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entity.Fields.Count))
            throw new InvalidOperationException("Entity metadata and built-in field keys must be unique.");
        Entities = Array.AsReadOnly(entities);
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
