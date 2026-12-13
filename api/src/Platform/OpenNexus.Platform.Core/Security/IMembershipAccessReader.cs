namespace OpenNexus.Platform.Core.Security;

// Trusted server-side use only. Identity and tenant must originate from verified/persisted context.
// Uncached so a background effect can check current sponsor access without an HTTP principal.
public interface IMembershipAccessReader
{
    Task<TenantAccess> ReadAsync(ExternalIdentity identity, Guid tenantId, CancellationToken cancellationToken);
}
