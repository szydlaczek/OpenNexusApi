using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Directory.Domain;

public sealed class Role : TenantEntity, IAggregateRoot
{
    private string[] _permissions = [];
    public string Name { get; private set; } = string.Empty;
    public bool IsOwner { get; private set; }
    public IReadOnlyList<string> Permissions => Array.AsReadOnly(_permissions);
    public long Version { get; private set; } = 1;
    private Role() { }
    private Role(Guid tenantId, string name, bool owner, string[] permissions) : base(tenantId)
    {
        Name = name;
        IsOwner = owner;
        _permissions = permissions;
    }

    public static Role CreateOwner(Guid tenantId) => new(tenantId, "Owner", true, []);
    public static Role Create(Guid tenantId, string name, IEnumerable<string> permissions, DirectoryActor actor)
    {
        actor.EnsureTenant(tenantId);
        var values = NormalizePermissions(permissions);
        actor.EnsureCanGrant(values);
        return new Role(tenantId, RoleName(name), false, values);
    }

    public void Update(long expectedVersion, string name, IEnumerable<string> permissions, DirectoryActor actor)
    {
        EnsureEditable();
        actor.EnsureCanManage(this);
        DirectoryVersion.Ensure(Version, expectedVersion);
        var values = NormalizePermissions(permissions);
        actor.EnsureCanGrant(values);
        var normalizedName = RoleName(name);
        Name = normalizedName;
        _permissions = values;
        Version++;
    }

    public void EnsureCanDelete(long expectedVersion, DirectoryActor actor, bool hasAssignments)
    {
        EnsureEditable();
        actor.EnsureCanManage(this);
        DirectoryVersion.Ensure(Version, expectedVersion);
        if (hasAssignments) throw new DomainException("role_in_use", "The role is still assigned to a membership.");
    }

    private void EnsureEditable()
    {
        if (IsOwner) throw new DomainException("system_owner_immutable", "The system Owner role cannot be edited or deleted.");
    }

    private static string RoleName(string name)
    {
        var value = DomainRules.Text(name, 100, "role_name");
        if (value.Equals("Owner", StringComparison.OrdinalIgnoreCase))
            throw new DomainException("reserved_role_name", "Owner is a reserved system role name.", DomainFailure.InvalidValue);
        return value;
    }

    private static string[] NormalizePermissions(IEnumerable<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        var values = permissions.ToArray();
        if (values.Length > 1000 || values.Any(value => string.IsNullOrWhiteSpace(value)))
            throw new DomainException("invalid_permissions", "Permissions must be nonempty names, at most 1000 entries.", DomainFailure.InvalidValue);
        return values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }
}
