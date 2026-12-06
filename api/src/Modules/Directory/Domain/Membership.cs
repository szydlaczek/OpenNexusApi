using OpenNexus.Platform.Core.MultiTenancy;

namespace OpenNexus.Modules.Directory.Domain;

public sealed class Membership : TenantEntity
{
    public Guid UserId { get; set; }
    public bool IsActive { get; set; } = true;
    public UserProfile User { get; set; } = null!;
    public List<MembershipRole> Roles { get; set; } = [];
}

public sealed class MembershipRole : TenantEntity
{
    public Guid MembershipId { get; set; }
    public Guid RoleId { get; set; }
    public Role Role { get; set; } = null!;
}
