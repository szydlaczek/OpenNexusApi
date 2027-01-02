namespace OpenNexus.Modules.__MODULE__.Domain;

using global::OpenNexus.Platform.Domain;
using global::System;

public sealed class __ENTITY__ : TenantEntity, IAggregateRoot
{
    public long Version { get; private set; } = 1;

    private __ENTITY__() { }
    private __ENTITY__(Guid tenantId) : base(tenantId) { }

    public static __ENTITY__ Create(Guid tenantId) => new(tenantId);
}
