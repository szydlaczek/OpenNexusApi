using System.Text.Json.Serialization;

namespace OpenNexus.Modules.Customers.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateCustomerBasicDetailsInput(
    string Name, string? Email = null, string? Phone = null,
    string Status = "Lead", long? ExpectedVersion = null)
{
    public UpdateCustomerInput ToInput() => new(Name, Email, Phone, Status, ExpectedVersion: ExpectedVersion);
}
