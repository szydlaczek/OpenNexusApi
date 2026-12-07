using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Directory.Domain;

// Directory roots are global; access to them is explicitly scoped in Directory features.
public sealed class Tenant : Entity, IAggregateRoot
{
    public string Name { get; private set; } = string.Empty;
    public bool IsActive { get; private set; } = true;
    private Tenant() { }
    private Tenant(Guid id, string name) : base(id) => Name = DomainRules.Text(name, 200, "tenant_name");
    public static Tenant Create(string name, Guid? id = null) => new(id ?? Guid.NewGuid(), name);

    public void Update(string name, bool isActive, bool provisioningAdministrator)
    {
        if (!IsActive && !provisioningAdministrator)
            throw new DomainException("tenant_restore_denied", "Only a provisioning administrator can restore a disabled tenant.", DomainFailure.AccessDenied);
        Name = DomainRules.Text(name, 200, "tenant_name");
        IsActive = isActive;
    }
}
