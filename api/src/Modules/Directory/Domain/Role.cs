using OpenNexus.Platform.Core.MultiTenancy;

namespace OpenNexus.Modules.Directory.Domain;

public sealed class Role : TenantEntity
{
    public string Name { get; set; } = string.Empty;
    public bool IsOwner { get; set; }
    public string[] Permissions { get; set; } = [];
}
