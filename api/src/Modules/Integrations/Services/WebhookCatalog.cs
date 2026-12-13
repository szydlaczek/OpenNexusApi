using OpenNexus.Platform.Core.Metadata;
namespace OpenNexus.Modules.Integrations.Services;

public sealed class WebhookCatalog(EntityMetadataRegistry registry)
{
    private static readonly string[] Eligible = ["customers.customer", "contacts.contact", "activities.activity", "sales.opportunity", "sales.quote", "sales.order"];
    public IReadOnlyList<EntityMetadata> Entities { get; } = registry.Entities.Where(e => Eligible.Contains(e.EntityType)).ToArray();
    public string[] Types => Entities.Select(e => e.EntityType).ToArray();
    public string? ReadPermission(string entityType) => Entities.SingleOrDefault(e => e.EntityType == entityType)?.ReadPermission;
}
