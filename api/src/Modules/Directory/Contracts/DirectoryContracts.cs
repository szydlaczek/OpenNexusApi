using OpenNexus.Modules.Directory.Domain;

namespace OpenNexus.Modules.Directory.Contracts;

public sealed record CreateTenantInput(string Name, Guid? Id = null);
public sealed record UpdateTenantInput(string Name, bool IsActive);
public sealed record ProfileInput(string DisplayName, string? Email = null);
public sealed record RoleInput(string Name, string[] Permissions);
public sealed record CreateMembershipInput(string Issuer, string Subject, string DisplayName, Guid[] RoleIds);
public sealed record UpdateMembershipInput(bool IsActive, Guid[] RoleIds);
public sealed record TenantResponse(Guid Id, string Name, bool IsActive);
public sealed record ProfileResponse(Guid? Id, string Issuer, string Subject, string DisplayName, string? Email);
public sealed record MeResponse(ProfileResponse Profile, Guid? TenantId, bool HasActiveMembership, bool IsOwner, string[] Permissions);
public sealed record RoleResponse(Guid Id, string Name, bool IsOwner, string[] Permissions);
public sealed record MembershipResponse(Guid Id, Guid UserId, string Issuer, string Subject,
    string DisplayName, string? Email, bool IsActive, Guid[] RoleIds)
{
    public static MembershipResponse From(Membership member) => new(member.Id, member.UserId,
        member.User.Issuer, member.User.Subject, member.User.DisplayName, member.User.Email,
        member.IsActive, member.Roles.Select(role => role.RoleId).Order().ToArray());
}
