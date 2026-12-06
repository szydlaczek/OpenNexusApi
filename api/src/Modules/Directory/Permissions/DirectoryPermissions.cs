namespace OpenNexus.Modules.Directory.Permissions;

public static class DirectoryPermissions
{
    public const string TenantsManage = "directory.tenants.manage";
    public const string RolesRead = "directory.roles.read";
    public const string RolesManage = "directory.roles.manage";
    public const string MembersRead = "directory.members.read";
    public const string MembersManage = "directory.members.manage";
    public static readonly IReadOnlyList<string> All = Array.AsReadOnly(new[]
    {
        TenantsManage, RolesRead, RolesManage, MembersRead, MembersManage
    });
}
