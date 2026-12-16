using System.Text.Json;
using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Contacts.Domain;

public sealed class Contact : TenantEntity, IAggregateRoot
{
    private JsonDocument _customFields = JsonDocument.Parse("{}");
    public string FirstName { get; private set; } = string.Empty;
    public string LastName { get; private set; } = string.Empty;
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public string? JobTitle { get; private set; }
    public Guid? CustomerId { get; private set; }
    public bool IsActive { get; private set; } = true;
    public long Version { get; private set; } = 1;
    public JsonElement CustomFields => _customFields.RootElement.Clone();
    private Contact() { }
    private Contact(Guid tenantId) : base(tenantId) { }

    public static Contact Create(Guid tenantId, string firstName, string lastName, string? email = null, string? phone = null,
        string? jobTitle = null, Guid? customerId = null, bool isActive = true, JsonElement? customFields = null)
    {
        var contact = new Contact(tenantId);
        contact.Configure(firstName, lastName, email, phone, jobTitle, customerId, isActive, customFields);
        return contact;
    }
    public void Update(long expectedVersion, string firstName, string lastName, string? email, string? phone,
        string? jobTitle, Guid? customerId, bool isActive, JsonElement? customFields)
    {
        EnsureVersion(expectedVersion);
        Configure(firstName, lastName, email, phone, jobTitle, customerId, isActive, customFields);
        Version++;
    }
    public void UpdateBasics(long expectedVersion, string firstName, string lastName, string? email, string? phone,
        string? jobTitle, bool isActive)
    {
        EnsureVersion(expectedVersion);
        ConfigureBasics(firstName, lastName, email, phone, jobTitle, isActive);
        Version++;
    }
    public void EnsureVersion(long expectedVersion)
    {
        if (expectedVersion != Version) throw new DomainException("contact_version_conflict", "The contact has changed. Reload it before editing.");
    }
    private void Configure(string firstName, string lastName, string? email, string? phone, string? jobTitle,
        Guid? customerId, bool isActive, JsonElement? customFields)
    {
        if (customerId is { } id) DomainRules.Identifier(id, "customer_id");
        if (customFields is { } fields && (fields.ValueKind != JsonValueKind.Object || fields.GetRawText().Length > 16384))
            throw new DomainException("invalid_custom_fields", "CustomFields must be an object up to 16384 characters.", DomainFailure.InvalidValue);
        var json = JsonDocument.Parse(customFields?.GetRawText() ?? "{}");
        ConfigureBasics(firstName, lastName, email, phone, jobTitle, isActive);
        CustomerId = customerId;
        _customFields = json;
    }
    private void ConfigureBasics(string firstName, string lastName, string? email, string? phone, string? jobTitle, bool isActive)
    {
        var first = DomainRules.Text(firstName, 100, "first_name");
        var last = DomainRules.Text(lastName, 100, "last_name");
        if (email is { Length: > 320 } || !string.IsNullOrEmpty(email) && !email.Contains('@') ||
            phone is { Length: > 50 } || jobTitle is { Length: > 100 })
            throw new DomainException("invalid_contact_details", "Contact email, phone or job title is invalid.", DomainFailure.InvalidValue);
        FirstName = first;
        LastName = last;
        Email = email?.Trim();
        Phone = phone?.Trim();
        JobTitle = jobTitle?.Trim();
        IsActive = isActive;
    }
}
