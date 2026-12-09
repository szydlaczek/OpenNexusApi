using System.Text.Json;

namespace OpenNexus.Modules.Customers.Contracts;

public sealed record UpdateCustomerInput(
    string Name, string? Email = null, string? Phone = null,
    string Status = "Lead", JsonElement? CustomFields = null, long? ExpectedVersion = null)
{
    public CustomerInput ToInput() => new(Name, Email, Phone, Status, CustomFields);
}
