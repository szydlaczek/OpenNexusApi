using System.Text.Json;
using OpenNexus.Modules.Contacts.Domain;

namespace OpenNexus.Modules.Contacts.Contracts;

public sealed record ContactInput(string FirstName, string LastName, string? Email = null, string? Phone = null,
    string? JobTitle = null, Guid? CustomerId = null, bool IsActive = true, JsonElement? CustomFields = null);
public sealed record UpdateContactInput(long ExpectedVersion, ContactInput Values);
public sealed record ContactResponse(Guid Id, string FirstName, string LastName, string? Email, string? Phone,
    string? JobTitle, Guid? CustomerId, bool IsActive, long Version, JsonElement CustomFields, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static ContactResponse From(Contact contact, JsonElement fields) => new(contact.Id, contact.FirstName, contact.LastName,
        contact.Email, contact.Phone, contact.JobTitle, contact.CustomerId, contact.IsActive, contact.Version, fields, contact.CreatedAt, contact.UpdatedAt);
}
