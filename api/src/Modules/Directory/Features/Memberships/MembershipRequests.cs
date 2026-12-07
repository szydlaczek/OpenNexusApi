using Mediator;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;

namespace OpenNexus.Modules.Directory.Features.Memberships;

public sealed record GetMembershipQuery(Guid Id) : PermissionRequest<MembershipResponse?>(DirectoryPermissions.MembersRead);
public sealed record ListMembershipsQuery(int Page = 1, int PageSize = 20)
    : PermissionRequest<PagedResult<MembershipResponse>>(DirectoryPermissions.MembersRead), IPagedRequest;
public sealed record CreateMembershipCommand(CreateMembershipInput Input)
    : PermissionRequest<MembershipResponse>(DirectoryPermissions.MembersManage), IHasInput<CreateMembershipInput>;
public sealed record UpdateMembershipCommand(Guid Id, UpdateMembershipInput Input)
    : PermissionRequest<MembershipResponse?>(DirectoryPermissions.MembersManage), IHasInput<UpdateMembershipInput>;

public sealed class GetMembershipHandler(DirectoryDbContext db) : IRequestHandler<GetMembershipQuery, MembershipResponse?>
{
    public async ValueTask<MembershipResponse?> Handle(GetMembershipQuery request, CancellationToken ct)
    {
        var member = await db.Memberships.AsNoTracking().Include(member => member.User).Include(member => member.Roles)
            .SingleOrDefaultAsync(member => member.Id == request.Id, ct);
        return member is null ? null : MembershipResponse.From(member);
    }
}

public sealed class ListMembershipsHandler(DirectoryDbContext db) : IRequestHandler<ListMembershipsQuery, PagedResult<MembershipResponse>>
{
    public async ValueTask<PagedResult<MembershipResponse>> Handle(ListMembershipsQuery request, CancellationToken ct)
    {
        var query = db.Memberships.AsNoTracking();
        var total = await query.CountAsync(ct);
        var members = await query.Include(member => member.User).Include(member => member.Roles)
            .OrderBy(member => member.User.DisplayName).ThenBy(member => member.Id)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToArrayAsync(ct);
        return new PagedResult<MembershipResponse>(members.Select(MembershipResponse.From).ToArray(), request.Page, request.PageSize, total);
    }
}

public sealed class CreateMembershipHandler(DirectoryDbContext db, DirectoryOperations operations)
    : IRequestHandler<CreateMembershipCommand, MembershipResponse>
{
    public async ValueTask<MembershipResponse> Handle(CreateMembershipCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await operations.LockActiveTenantAsync(ct);
        var actor = await operations.ActorAsync(ct);
        var roles = await operations.GetRolesAsync(request.Input.RoleIds, ct);
        var identity = new UserIdentity(request.Input.Issuer, request.Input.Subject);
        var profile = await db.Users.SingleOrDefaultAsync(user => user.Issuer == identity.Issuer && user.Subject == identity.Subject, ct);
        if (profile is null)
        {
            profile = UserProfile.Create(identity, request.Input.DisplayName);
            db.Users.Add(profile);
        }
        var member = Membership.Create(operations.TenantId, profile, roles, actor);
        db.Memberships.Add(member);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return MembershipResponse.From(member);
    }
}

public sealed class UpdateMembershipHandler(DirectoryDbContext db, DirectoryOperations operations)
    : IRequestHandler<UpdateMembershipCommand, MembershipResponse?>
{
    public async ValueTask<MembershipResponse?> Handle(UpdateMembershipCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await operations.LockActiveTenantAsync(ct);
        var member = await db.Memberships.Include(member => member.User)
            .Include(member => member.Roles).ThenInclude(assignment => assignment.Role)
            .SingleOrDefaultAsync(member => member.Id == request.Id, ct);
        if (member is null) return null;
        var roles = await operations.GetRolesAsync(request.Input.RoleIds, ct);
        // Consistency facts are read while holding the tenant lock; Domain decides whether the change is legal.
        var hasAnotherOwner = await db.Memberships.AnyAsync(other => other.Id != member.Id && other.IsActive &&
            other.Roles.Any(assignment => assignment.Role.IsOwner), ct);
        var previous = member.Roles.ToArray();
        member.ChangeAccess(request.Input.IsActive, roles, await operations.ActorAsync(ct), hasAnotherOwner);
        db.MembershipRoles.RemoveRange(previous.Where(assignment => !member.Roles.Contains(assignment)));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return MembershipResponse.From(member);
    }
}
