using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Metadata.Domain;
using OpenNexus.Modules.Metadata.Persistence;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Metadata.Services;

public sealed class CustomFieldService(MetadataDbContext db, EntityMetadataRegistry registry, ICurrentUser user,
    ITenantContext tenant, IUserAccessService accessService) : ICustomFieldService
{
    public async Task<ICustomFieldSchema> LoadAsync(string entityType, CancellationToken cancellationToken)
    {
        if (registry.Find(entityType) is null) throw new InvalidOperationException("Entity metadata is not registered.");
        var access = await accessService.GetAccessAsync(user.Principal, tenant.RequiredTenantId, cancellationToken);
        if (!access.IsActive) throw new RequestAccessDeniedException();
        var fields = await db.Fields.AsNoTracking().Where(field => field.EntityType == entityType)
            .OrderBy(field => field.DisplayOrder).ThenBy(field => field.Key).ToArrayAsync(cancellationToken);
        return new CustomFieldSchema(fields, access.Permissions);
    }
}

internal sealed class CustomFieldSchema(CustomFieldDefinition[] definitions, IReadOnlySet<string> permissions) : ICustomFieldSchema
{
    public bool IsConfigured => definitions.Length != 0;
    private bool CanRead(CustomFieldDefinition field) => field.ReadPermission is null || permissions.Contains(field.ReadPermission);
    private bool CanWrite(CustomFieldDefinition field) => CanRead(field) && (field.WritePermission is null || permissions.Contains(field.WritePermission));
    public IReadOnlyList<CustomFieldMetadata> Fields => Array.AsReadOnly(definitions.Where(definition => definition.IsActive && CanRead(definition))
        .Select(definition => new CustomFieldMetadata(definition.Id, definition.Key, definition.Label, definition.Type.ToString(), definition.Required,
            definition.Description, definition.DisplayOrder, definition.MaxLength, definition.Minimum, definition.Maximum, definition.Options, CanWrite(definition))).ToArray());

    public JsonElement PrepareWrite(JsonElement? input, JsonElement? existing = null)
    {
        var incoming = ReadObject(input);
        var previous = ReadObject(existing);
        if (!IsConfigured) return Serialize(incoming);
        var errors = new List<ValidationFailure>();
        var output = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var byKey = definitions.ToDictionary(field => field.Key, StringComparer.Ordinal);
        foreach (var (key, value) in incoming)
        {
            if (!byKey.TryGetValue(key, out var field))
            {
                if (!previous.TryGetValue(key, out var old) || !JsonElement.DeepEquals(old, value))
                    errors.Add(new ValidationFailure($"CustomFields.{key}", "This custom field is not defined."));
                continue;
            }
            if (!CanWrite(field)) throw new RequestAccessDeniedException();
            if (!field.IsActive && (!previous.TryGetValue(key, out var oldValue) || !JsonElement.DeepEquals(oldValue, value)))
                errors.Add(new ValidationFailure($"CustomFields.{key}", "This custom field is archived."));
        }
        // Historical unknown, archived and restricted values survive PUT, including when omitted.
        foreach (var (key, value) in previous)
            if (!byKey.TryGetValue(key, out var field) || !field.IsActive || !CanWrite(field)) output[key] = value;
        foreach (var field in definitions.Where(field => field.IsActive))
        {
            if (!CanWrite(field))
            {
                if (field.Required && !previous.ContainsKey(field.Key)) throw new RequestAccessDeniedException();
                continue;
            }
            incoming.TryGetValue(field.Key, out var value);
            if (field.ValidateValue(value) is { } message) errors.Add(new ValidationFailure($"CustomFields.{field.Key}", message));
            if (value.ValueKind != JsonValueKind.Undefined) output[field.Key] = value;
        }
        if (errors.Count != 0) throw new ValidationException(errors);
        return Serialize(output);
    }

    public JsonElement Read(JsonElement stored)
    {
        var hidden = definitions.Where(field => !CanRead(field)).Select(field => field.Key).ToHashSet(StringComparer.Ordinal);
        return JsonSerializer.SerializeToElement(stored.EnumerateObject().Where(property => !hidden.Contains(property.Name))
            .ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal));
    }

    public JsonElement CreateScalarFilter(string key, string jsonValue)
    {
        var field = definitions.SingleOrDefault(field => field.Key == key && field.IsActive);
        if (field is null) throw InvalidFilter("Filter requires an active custom field definition.");
        if (!CanRead(field)) throw new RequestAccessDeniedException();
        if (field.Type == CustomFieldType.MultiSelect) throw InvalidFilter("Equality filters support scalar fields only.");
        JsonElement value;
        try { using var document = JsonDocument.Parse(jsonValue); value = document.RootElement.Clone(); }
        catch (JsonException) { throw InvalidFilter("customValue must be a JSON scalar."); }
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Array or JsonValueKind.Object || field.ValidateValue(value) is not null)
            throw InvalidFilter("Filter value must match the configured scalar type and validation rules.");
        return JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement> { [key] = value });
    }

    private static Dictionary<string, JsonElement> ReadObject(JsonElement? element)
    {
        if (element is null) return new(StringComparer.Ordinal);
        if (element.Value.ValueKind != JsonValueKind.Object || element.Value.GetRawText().Length > 16384)
            throw new ValidationException([new ValidationFailure("CustomFields", "CustomFields must be an object up to 16384 characters.")]);
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.Value.EnumerateObject())
            if (!result.TryAdd(property.Name, property.Value.Clone()))
                throw new ValidationException([new ValidationFailure("CustomFields", "Duplicate custom field keys are not allowed.")]);
        return result;
    }

    private static JsonElement Serialize(Dictionary<string, JsonElement> values)
    {
        var result = JsonSerializer.SerializeToElement(values);
        if (result.GetRawText().Length > 16384)
            throw new ValidationException([new ValidationFailure("CustomFields", "CustomFields cannot exceed 16384 characters after preserving protected values.")]);
        return result;
    }
    private static ValidationException InvalidFilter(string message) => new([new ValidationFailure("CustomValue", message)]);
}
