using System.Text.Json;

namespace OpenNexus.Modules.Customers.Contracts;

// TenantId and audit fields are deliberately not part of the client input.
public sealed record CustomerInput(
    string Name, string? Email = null, string? Phone = null,
    string Status = "Lead", JsonElement? CustomFields = null);
