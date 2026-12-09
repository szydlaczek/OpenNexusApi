using OpenNexus.Modules.Metadata.Domain;
using OpenNexus.Platform.Core.Metadata;

namespace OpenNexus.Modules.Metadata.Contracts;

public sealed record FieldSettingsInput(string Label, bool Required = false, string? Description = null, int DisplayOrder = 0,
    int? MaxLength = null, decimal? Minimum = null, decimal? Maximum = null, IReadOnlyList<string>? Options = null,
    string? ReadPermission = null, string? WritePermission = null)
{
    public FieldConfiguration ToDomain() => new(Label, Required, Description, DisplayOrder, MaxLength, Minimum, Maximum, Options, ReadPermission, WritePermission);
}
public sealed record CreateFieldInput(string EntityType, string Key, string Type, FieldSettingsInput Configuration);
public sealed record UpdateFieldInput(long ExpectedVersion, FieldSettingsInput Configuration, bool IsActive = true);
public sealed record FieldDefinitionResponse(Guid Id, string EntityType, string Key, string Type,
    FieldSettingsInput Configuration, bool IsActive, long Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static FieldDefinitionResponse From(CustomFieldDefinition field) => new(field.Id, field.EntityType, field.Key, field.Type.ToString(),
        new(field.Label, field.Required, field.Description, field.DisplayOrder, field.MaxLength, field.Minimum, field.Maximum,
            field.Options, field.ReadPermission, field.WritePermission), field.IsActive, field.Version, field.CreatedAt, field.UpdatedAt);
}
public sealed record EntitySummaryResponse(string EntityType, string Module, string Label);
public sealed record EntityMetadataResponse(string EntityType, string Module, string Label, IReadOnlyList<BuiltInFieldMetadata> Fields,
    bool IsSchemaConfigured, IReadOnlyList<CustomFieldMetadata> CustomFields,
    IReadOnlyList<OperationCapabilityResponse> Operations, string CapabilityScope = "entity");

public sealed record ConditionalPermissionCapability(string Condition, IReadOnlyList<string> RequiredPermissions, bool IsGranted);
public sealed record OperationCapabilityResponse(string Key, string HttpMethod, string Route,
    IReadOnlyList<string> RequiredPermissions, bool IsGranted, string? ExpectedVersionLocation,
    IReadOnlyList<string> AllowedRecordStatuses, IReadOnlyList<string> InitialStatuses,
    IReadOnlyList<OperationTransitionMetadata> Transitions,
    IReadOnlyList<ConditionalPermissionCapability> ConditionalPermissions, IReadOnlyList<string> Constraints);
public sealed record EntityOperationsResponse(string EntityType, string Scope, IReadOnlyList<OperationCapabilityResponse> Operations);
