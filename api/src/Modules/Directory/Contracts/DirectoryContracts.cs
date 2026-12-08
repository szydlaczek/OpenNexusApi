using OpenNexus.Modules.Directory.Domain;

namespace OpenNexus.Modules.Directory.Contracts;

public sealed record CreateTenantInput(string Name, Guid? Id = null);
public sealed record UpdateTenantInput(string Name, bool IsActive, long? ExpectedVersion = null);
public sealed record ProfileInput(string DisplayName, string? Email = null, long? ExpectedVersion = null);
public sealed record RoleInput(string Name, string[] Permissions);
public sealed record UpdateRoleInput(string Name, string[] Permissions, long? ExpectedVersion = null);
public sealed record CreateMembershipInput(string Issuer, string Subject, string DisplayName, Guid[] RoleIds);
public sealed record UpdateMembershipInput(bool IsActive, Guid[] RoleIds, long? ExpectedVersion = null);
public sealed record TenantResponse(Guid Id, string Name, bool IsActive, long Version);
public sealed record ProfileResponse(Guid? Id, string Issuer, string Subject, string DisplayName, string? Email, long Version);
public sealed record MeResponse(ProfileResponse Profile, Guid? TenantId, bool HasActiveMembership, bool IsOwner, string[] Permissions);
public sealed record RoleResponse(Guid Id, string Name, bool IsOwner, string[] Permissions, long Version);
public sealed record MembershipResponse(Guid Id, Guid UserId, string Issuer, string Subject,
    string DisplayName, string? Email, bool IsActive, Guid[] RoleIds, long Version)
{
    public static MembershipResponse From(Membership member) => new(member.Id, member.UserId,
        member.User.Issuer, member.User.Subject, member.User.DisplayName, member.User.Email,
        member.IsActive, member.Roles.Select(role => role.RoleId).Order().ToArray(), member.Version);
}
