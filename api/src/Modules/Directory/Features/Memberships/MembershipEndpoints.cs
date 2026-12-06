using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Features.Memberships;

internal static class MembershipEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/memberships").WithTags("Directory");
        group.MapGet("", ListAsync).WithName("GetMemberships").RequireAuthorization(DirectoryPermissions.MembersRead)
            .Produces<PagedResult<MembershipResponse>>().ProducesValidationProblem();
        group.MapGet("/{id:guid}", GetAsync).WithName("GetMembership").RequireAuthorization(DirectoryPermissions.MembersRead)
            .Produces<MembershipResponse>().Produces(StatusCodes.Status404NotFound);
        group.MapPost("", CreateAsync).WithName("CreateMembership").RequireAuthorization(DirectoryPermissions.MembersManage)
            .AddEndpointFilter<ValidationFilter<CreateMembershipInput>>()
            .Produces<MembershipResponse>(StatusCodes.Status201Created).ProducesValidationProblem();
        group.MapPut("/{id:guid}", UpdateAsync).WithName("UpdateMembership").RequireAuthorization(DirectoryPermissions.MembersManage)
            .AddEndpointFilter<ValidationFilter<UpdateMembershipInput>>().Produces<MembershipResponse>().ProducesValidationProblem();
    }

    private static async Task<IResult> GetAsync(Guid id, DirectoryDbContext db, CancellationToken cancellationToken)
    {
        var member = await db.Memberships.AsNoTracking().Include(member => member.User).Include(member => member.Roles)
            .SingleOrDefaultAsync(member => member.Id == id, cancellationToken);
        return member is null ? Results.NotFound() : Results.Ok(MembershipResponse.From(member));
    }

    private static async Task<IResult> ListAsync(DirectoryDbContext db,
        CancellationToken cancellationToken, int page = 1, int pageSize = 20)
    {
        if (!DirectoryValidation.ValidPage(page, pageSize)) return DirectoryValidation.InvalidPage();
        var query = db.Memberships.AsNoTracking();
        var total = await query.CountAsync(cancellationToken);
        var members = await query.Include(member => member.User).Include(member => member.Roles)
            .OrderBy(member => member.User.DisplayName).ThenBy(member => member.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(cancellationToken);
        return Results.Ok(new PagedResult<MembershipResponse>(members.Select(MembershipResponse.From).ToArray(), page, pageSize, total));
    }

    private static async Task<IResult> CreateAsync(CreateMembershipInput input, ClaimsPrincipal user, DirectoryDbContext db,
        DirectoryOperations operations, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await operations.LockTenantAsync(cancellationToken) is not { IsActive: true }) return Results.Forbid();
        var actor = await operations.AccessAsync(user, cancellationToken);
        var roles = await operations.GetRolesAsync(input.RoleIds, cancellationToken);
        if (roles is null) return DirectoryValidation.InvalidRoles();
        if (roles.Any(role => !operations.CanGrant(actor, role))) return Results.Forbid();
        var identity = new ExternalIdentity(input.Issuer, input.Subject);
        var profile = await DirectoryOperations.FindUserAsync(db, identity, cancellationToken);
        if (profile is null)
        {
            profile = new UserProfile { Issuer = identity.Issuer, Subject = identity.Subject, DisplayName = input.DisplayName.Trim() };
            db.Users.Add(profile);
        }
        var member = new Membership
        {
            UserId = profile.Id, User = profile, Roles = roles.Select(DirectoryOperations.Assignment).ToList()
        };
        db.Memberships.Add(member);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Created($"/api/memberships/{member.Id}", MembershipResponse.From(member));
    }

    private static async Task<IResult> UpdateAsync(Guid id, UpdateMembershipInput input, ClaimsPrincipal user,
        DirectoryDbContext db, DirectoryOperations operations, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await operations.LockTenantAsync(cancellationToken) is not { IsActive: true }) return Results.Forbid();
        var member = await db.Memberships.Include(member => member.User)
            .Include(member => member.Roles).ThenInclude(assignment => assignment.Role)
            .SingleOrDefaultAsync(member => member.Id == id, cancellationToken);
        if (member is null) return Results.NotFound();
        var actor = await operations.AccessAsync(user, cancellationToken);
        var roles = await operations.GetRolesAsync(input.RoleIds, cancellationToken);
        if (roles is null) return DirectoryValidation.InvalidRoles();
        if (roles.Any(role => !operations.CanGrant(actor, role)) ||
            member.Roles.Any(assignment => !operations.CanGrant(actor, assignment.Role))) return Results.Forbid();

        var removesOwner = member.IsActive && member.Roles.Any(assignment => assignment.Role.IsOwner) &&
            (!input.IsActive || !roles.Any(role => role.IsOwner));
        if (removesOwner && !await db.Memberships.AnyAsync(other => other.Id != id && other.IsActive &&
                other.Roles.Any(assignment => assignment.Role.IsOwner), cancellationToken))
            return DirectoryValidation.Conflict("The last active Owner cannot be disabled or demoted.");

        member.IsActive = input.IsActive;
        var removed = member.Roles.Where(assignment => !input.RoleIds.Contains(assignment.RoleId)).ToArray();
        foreach (var assignment in removed)
        {
            member.Roles.Remove(assignment);
            db.MembershipRoles.Remove(assignment);
        }
        var existing = member.Roles.Select(assignment => assignment.RoleId).ToHashSet();
        foreach (var role in roles.Where(role => !existing.Contains(role.Id))) member.Roles.Add(DirectoryOperations.Assignment(role));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Ok(MembershipResponse.From(member));
    }
}
