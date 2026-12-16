using System.Text.Json;
using System.Text.Json.Serialization;
using OpenNexus.Modules.Contacts.Domain;

namespace OpenNexus.Modules.Contacts.Contracts;

public sealed record ContactInput(string FirstName, string LastName, string? Email = null, string? Phone = null,
    string? JobTitle = null, Guid? CustomerId = null, bool IsActive = true, JsonElement? CustomFields = null);
public sealed record UpdateContactInput(long ExpectedVersion, ContactInput Values);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateContactBasicDetailsInput(string FirstName, string LastName, [property: JsonRequired] bool IsActive,
    long ExpectedVersion, string? Email = null, string? Phone = null, string? JobTitle = null)
{
    public UpdateContactInput ToInput() => new(ExpectedVersion,
        new ContactInput(FirstName, LastName, Email, Phone, JobTitle, IsActive: IsActive));
}

public sealed record ContactResponse(Guid Id, string FirstName, string LastName, string? Email, string? Phone,
    string? JobTitle, Guid? CustomerId, bool IsActive, long Version, JsonElement CustomFields, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static ContactResponse From(Contact contact, JsonElement fields) => new(contact.Id, contact.FirstName, contact.LastName,
        contact.Email, contact.Phone, contact.JobTitle, contact.CustomerId, contact.IsActive, contact.Version, fields, contact.CreatedAt, contact.UpdatedAt);
}
