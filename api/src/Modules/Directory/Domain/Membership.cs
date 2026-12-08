using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Directory.Domain;

public sealed class Membership : TenantEntity, IAggregateRoot
{
    private readonly List<MembershipRole> _roles = [];
    public Guid UserId { get; private set; }
    public bool IsActive { get; private set; } = true;
    public UserProfile User { get; private set; } = null!;
    public IReadOnlyCollection<MembershipRole> Roles => _roles.AsReadOnly();
    public bool IsOwner => _roles.Any(assignment => assignment.Role.IsOwner);
    public long Version { get; private set; } = 1;
    private Membership() { }
    private Membership(Guid tenantId, UserProfile user) : base(tenantId) => (UserId, User) = (user.Id, user);

    public static Membership Create(Guid tenantId, UserProfile user, IReadOnlyCollection<Role> roles, DirectoryActor actor)
    {
        ArgumentNullException.ThrowIfNull(user);
        EnsureRoles(tenantId, roles, actor);
        var membership = new Membership(tenantId, user);
        membership._roles.AddRange(roles.Select(MembershipRole.Create));
        return membership;
    }

    public void ChangeAccess(long expectedVersion, bool isActive, IReadOnlyCollection<Role> roles, DirectoryActor actor, bool hasAnotherActiveOwner)
    {
        EnsureRoles(TenantId, roles, actor);
        foreach (var assignment in _roles) actor.EnsureCanManage(assignment.Role);
        DirectoryVersion.Ensure(Version, expectedVersion);
        if (IsActive && IsOwner && (!isActive || !roles.Any(role => role.IsOwner)) && !hasAnotherActiveOwner)
            throw new DomainException("last_owner_required", "The last active Owner cannot be disabled or demoted.");
        var requested = roles.Select(role => role.Id).ToHashSet();
        _roles.RemoveAll(assignment => !requested.Contains(assignment.RoleId));
        var existing = _roles.Select(assignment => assignment.RoleId).ToHashSet();
        _roles.AddRange(roles.Where(role => !existing.Contains(role.Id)).Select(MembershipRole.Create));
        IsActive = isActive;
        Version++;
    }

    private static void EnsureRoles(Guid tenantId, IReadOnlyCollection<Role> roles, DirectoryActor actor)
    {
        actor.EnsureTenant(tenantId);
        if (roles.Count > 100 || roles.Select(role => role.Id).Distinct().Count() != roles.Count)
            throw new DomainException("invalid_roles", "Supply at most 100 distinct roles.", DomainFailure.InvalidValue);
        foreach (var role in roles) actor.EnsureCanManage(role);
    }
}

public sealed class MembershipRole : TenantEntity
{
    public Guid MembershipId { get; private set; }
    public Guid RoleId { get; private set; }
    public Role Role { get; private set; } = null!;
    private MembershipRole() { }
    private MembershipRole(Role role) : base(role.TenantId) => (RoleId, Role) = (role.Id, role);
    internal static MembershipRole Create(Role role) => new(role);
}
