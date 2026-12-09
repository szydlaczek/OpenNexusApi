using System.Text.Json;
using OpenNexus.Modules.Customers.Domain;

namespace OpenNexus.Modules.Customers.Contracts;

public sealed record CustomerResponse(
    Guid Id, string Name, string? Email, string? Phone, string Status,
    JsonElement CustomFields, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, long Version)
{
    public static CustomerResponse From(Customer customer) => new(
        customer.Id, customer.Name, customer.Email, customer.Phone, customer.Status.ToString(),
        customer.CustomFields, customer.CreatedAt, customer.UpdatedAt, customer.Version);
}
