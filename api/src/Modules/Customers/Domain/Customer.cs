using System.Text.Json;
using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Customers.Domain;

public enum CustomerStatus { Lead, Active, Inactive }

public sealed class Customer : TenantEntity, IAggregateRoot
{
    private JsonDocument _customFields = JsonDocument.Parse("{}");
    public string Name { get; private set; } = string.Empty;
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public CustomerStatus Status { get; private set; }
    public long Version { get; private set; } = 1;
    public JsonElement CustomFields => _customFields.RootElement.Clone();
    private Customer() { }
    private Customer(Guid tenantId) : base(tenantId) { }

    public static Customer Create(Guid tenantId, string name, string? email = null, string? phone = null,
        string status = "Lead", JsonElement? customFields = null)
    {
        var customer = new Customer(tenantId);
        customer.Configure(name, email, phone, status, customFields);
        return customer;
    }

    public void Update(long expectedVersion, string name, string? email, string? phone, string status, JsonElement? customFields)
    {
        EnsureVersion(expectedVersion);
        Configure(name, email, phone, status, customFields);
        Version++;
    }

    public void UpdateBasics(long expectedVersion, string name, string? email, string? phone, string status)
    {
        EnsureVersion(expectedVersion);
        ConfigureBasics(name, email, phone, status);
        Version++;
    }

    public void EnsureVersion(long expectedVersion)
    {
        if (expectedVersion <= 0 || expectedVersion != Version || Version == long.MaxValue)
            throw new DomainException("customer_version_conflict", "The customer has changed. Reload it before editing.");
    }

    private void Configure(string name, string? email, string? phone, string status, JsonElement? customFields)
    {
        if (customFields is { } fields && (fields.ValueKind != JsonValueKind.Object || fields.GetRawText().Length > 16_384))
            throw new DomainException("invalid_custom_fields", "CustomFields must be an object up to 16384 characters.", DomainFailure.InvalidValue);
        var json = JsonDocument.Parse(customFields?.GetRawText() ?? "{}");
        ConfigureBasics(name, email, phone, status);
        _customFields = json;
    }

    private void ConfigureBasics(string name, string? email, string? phone, string status)
    {
        var normalizedName = DomainRules.Text(name, 200, "customer_name");
        if (email is { Length: > 320 } || !string.IsNullOrEmpty(email) && !email.Contains('@') || phone is { Length: > 50 })
            throw new DomainException("invalid_contact", "Customer contact details are invalid.", DomainFailure.InvalidValue);
        if (!Enum.TryParse<CustomerStatus>(status, out var parsed) || !Enum.IsDefined(parsed) || status != parsed.ToString())
            throw new DomainException("invalid_status", "Status must be Lead, Active or Inactive.", DomainFailure.InvalidValue);
        Name = normalizedName;
        Email = email?.Trim();
        Phone = phone?.Trim();
        Status = parsed;
    }
}
