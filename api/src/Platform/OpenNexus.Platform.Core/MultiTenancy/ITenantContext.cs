namespace OpenNexus.Platform.Core.MultiTenancy;

public interface ITenantContext
{
    Guid? TenantId { get; }

    Guid RequiredTenantId => TenantId is { } id && id != Guid.Empty
        ? id
        : throw new InvalidOperationException("A valid authenticated tenant is required.");
}
