using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Metadata.Domain;

public enum CustomFieldType { Text, Integer, Decimal, Boolean, Date, Select, MultiSelect }

public sealed record FieldConfiguration(string Label, bool Required = false, string? Description = null,
    int DisplayOrder = 0, int? MaxLength = null, decimal? Minimum = null, decimal? Maximum = null,
    IReadOnlyList<string>? Options = null, string? ReadPermission = null, string? WritePermission = null);

public sealed class CustomFieldDefinition : TenantEntity, IAggregateRoot
{
    private string[] _options = [];
    public string EntityType { get; private set; } = string.Empty;
    public string Key { get; private set; } = string.Empty;
    public CustomFieldType Type { get; private set; }
    public string Label { get; private set; } = string.Empty;
    public bool Required { get; private set; }
    public string? Description { get; private set; }
    public int DisplayOrder { get; private set; }
    public int? MaxLength { get; private set; }
    public decimal? Minimum { get; private set; }
    public decimal? Maximum { get; private set; }
    public IReadOnlyList<string> Options => Array.AsReadOnly(_options);
    public string? ReadPermission { get; private set; }
    public string? WritePermission { get; private set; }
    public bool IsActive { get; private set; } = true;
    public long Version { get; private set; } = 1;
    private CustomFieldDefinition() { }
    private CustomFieldDefinition(Guid tenantId, string entityType, string key, CustomFieldType type) : base(tenantId)
        => (EntityType, Key, Type) = (entityType, key, type);

    public static CustomFieldDefinition Create(Guid tenantId, string entityType, string key, CustomFieldType type, FieldConfiguration configuration)
    {
        if (entityType is null || !Regex.IsMatch(entityType, "^[a-z][a-z0-9_]*\\.[a-z][a-z0-9_]*$", RegexOptions.CultureInvariant) || entityType.Length > 100)
            throw Invalid("Entity type must be a registered module.entity identifier.");
        if (key is null || !Regex.IsMatch(key, "^[a-z][a-z0-9_]{0,63}$", RegexOptions.CultureInvariant))
            throw Invalid("Field key must be lowercase snake_case, starting with a letter, up to 64 characters.");
        if (!Enum.IsDefined(type)) throw Invalid("Unknown custom field type.");
        var field = new CustomFieldDefinition(tenantId, entityType, key, type);
        field.Configure(configuration);
        return field;
    }

    public void Update(FieldConfiguration configuration, bool isActive, long expectedVersion)
    {
        EnsureVersion(expectedVersion);
        Configure(configuration);
        IsActive = isActive;
        Version++;
    }

    public void Archive(long expectedVersion)
    {
        EnsureVersion(expectedVersion);
        if (IsActive) { IsActive = false; Version++; }
    }

    private void EnsureVersion(long expectedVersion)
    {
        if (expectedVersion != Version) throw new DomainException("field_version_conflict", "The field definition has changed. Reload it before editing.");
    }

    private void Configure(FieldConfiguration configuration)
    {
        var label = DomainRules.Text(configuration.Label, 200, "field_label");
        var options = configuration.Options?.ToArray() ?? [];
        var choice = Type is CustomFieldType.Select or CustomFieldType.MultiSelect;
        var numeric = Type is CustomFieldType.Integer or CustomFieldType.Decimal;
        if (configuration.Description is { Length: > 1000 } || configuration.DisplayOrder is < 0 or > 10000 ||
            configuration.MaxLength is < 1 or > 4096 || Type != CustomFieldType.Text && configuration.MaxLength is not null ||
            !numeric && (configuration.Minimum is not null || configuration.Maximum is not null) ||
            configuration.Minimum is { } min && configuration.Maximum is { } max && min > max ||
            choice && (options.Length is < 1 or > 100 || options.Any(option => string.IsNullOrWhiteSpace(option) || option.Length > 100) ||
                options.Distinct(StringComparer.Ordinal).Count() != options.Length) || !choice && options.Length != 0 ||
            !ValidPermission(configuration.ReadPermission) || !ValidPermission(configuration.WritePermission))
            throw Invalid("The field validation, choices, presentation or permission configuration is invalid.");
        Label = label;
        Required = configuration.Required;
        Description = configuration.Description?.Trim();
        DisplayOrder = configuration.DisplayOrder;
        MaxLength = configuration.MaxLength;
        Minimum = configuration.Minimum;
        Maximum = configuration.Maximum;
        _options = options;
        ReadPermission = configuration.ReadPermission;
        WritePermission = configuration.WritePermission;
    }

    public string? ValidateValue(JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return Required ? "A value is required." : null;
        switch (Type)
        {
            case CustomFieldType.Text:
                if (value.ValueKind != JsonValueKind.String) return "Expected text.";
                var text = value.GetString()!;
                if (Required && string.IsNullOrWhiteSpace(text)) return "A value is required.";
                return text.Length > (MaxLength ?? 4096) ? $"Text cannot exceed {MaxLength ?? 4096} characters." : null;
            case CustomFieldType.Integer:
            case CustomFieldType.Decimal:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number) ||
                    Type == CustomFieldType.Integer && (!value.TryGetInt64(out _)))
                    return Type == CustomFieldType.Integer ? "Expected a 64-bit integer." : "Expected a decimal number.";
                return Minimum is { } min && number < min || Maximum is { } max && number > max ? "Value is outside the configured range." : null;
            case CustomFieldType.Boolean:
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : "Expected a boolean.";
            case CustomFieldType.Date:
                return value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _) ? null : "Expected a date in yyyy-MM-dd format.";
            case CustomFieldType.Select:
                return value.ValueKind == JsonValueKind.String && _options.Contains(value.GetString(), StringComparer.Ordinal) ? null : "Select a configured choice.";
            case CustomFieldType.MultiSelect:
                if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 100) return "Expected an array of configured choices.";
                var items = value.EnumerateArray().ToArray();
                if (items.Any(item => item.ValueKind != JsonValueKind.String || !_options.Contains(item.GetString(), StringComparer.Ordinal)) ||
                    items.Select(item => item.GetString()).Distinct(StringComparer.Ordinal).Count() != items.Length)
                    return "Choices must be configured and distinct.";
                return Required && items.Length == 0 ? "A value is required." : null;
            default: throw Invalid("Unknown custom field type.");
        }
    }

    private static bool ValidPermission(string? permission) => permission is null || !string.IsNullOrWhiteSpace(permission) && permission.Length <= 200;
    private static DomainException Invalid(string message) => new("invalid_field_definition", message, DomainFailure.InvalidValue);
}
