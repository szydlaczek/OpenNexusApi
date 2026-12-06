using System.Text.Json;
using OpenNexus.Platform.Core.MultiTenancy;

namespace OpenNexus.Modules.Customers.Domain;

public sealed class Customer : TenantEntity
{
    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string Status { get; set; } = "Lead";
    public JsonDocument CustomFields { get; set; } = JsonDocument.Parse("{}");
}
