using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Features.Tenants;

internal static class TenantEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/tenants").WithTags("Directory")
            .RequireAuthorization(SecurityPolicies.AuthenticatedIdentity);
        group.MapGet("", ListAsync).WithName("GetMyTenants").Produces<PagedResult<TenantResponse>>().ProducesValidationProblem();
        group.MapGet("/{id:guid}", GetAsync).WithName("GetMyTenant").Produces<TenantResponse>().Produces(StatusCodes.Status404NotFound);
        group.MapPost("", CreateAsync).WithName("CreateTenant").AddEndpointFilter<ValidationFilter<CreateTenantInput>>()
            .Produces<TenantResponse>(StatusCodes.Status201Created).ProducesValidationProblem();
        group.MapPut("/{id:guid}", UpdateAsync).WithName("UpdateTenant").AddEndpointFilter<ValidationFilter<UpdateTenantInput>>()
            .Produces<TenantResponse>().ProducesValidationProblem();
    }

    private static async Task<IResult> GetAsync(Guid id, ClaimsPrincipal user, DirectoryDbContext db, CancellationToken cancellationToken)
    {
        var identity = ExternalIdentity.From(user)!;
        // Same explicit self-only exception to query filters as the organization selector/list.
        var member = await db.Memberships.IgnoreQueryFilters().AnyAsync(member => member.TenantId == id && member.IsActive &&
            member.User.Issuer == identity.Issuer && member.User.Subject == identity.Subject, cancellationToken);
        if (!member) return Results.NotFound();
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(tenant => tenant.Id == id && tenant.IsActive, cancellationToken);
        return tenant is null ? Results.NotFound() : Results.Ok(new TenantResponse(tenant.Id, tenant.Name, tenant.IsActive));
    }

    private static async Task<IResult> ListAsync(ClaimsPrincipal user, DirectoryDbContext db,
        CancellationToken cancellationToken, int page = 1, int pageSize = 20)
    {
        if (!DirectoryValidation.ValidPage(page, pageSize)) return DirectoryValidation.InvalidPage();
        var identity = ExternalIdentity.From(user)!;
        // Explicit global lookup: only memberships of this verified issuer/subject, never caller-supplied user IDs.
        var tenantIds = db.Memberships.IgnoreQueryFilters().Where(member => member.IsActive &&
            member.User.Issuer == identity.Issuer && member.User.Subject == identity.Subject).Select(member => member.TenantId);
        var query = db.Tenants.AsNoTracking().Where(tenant => tenant.IsActive && tenantIds.Contains(tenant.Id));
        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderBy(tenant => tenant.Name).ThenBy(tenant => tenant.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(tenant => new TenantResponse(tenant.Id, tenant.Name, tenant.IsActive)).ToArrayAsync(cancellationToken);
        return Results.Ok(new PagedResult<TenantResponse>(items, page, pageSize, total));
    }

    private static async Task<IResult> CreateAsync(CreateTenantInput input, ClaimsPrincipal user,
        IOptions<ProvisioningOptions> options, DbContextOptions<DirectoryDbContext> dbOptions, CancellationToken cancellationToken)
    {
        if (!options.Value.Allows(user)) return Results.Forbid();
        var tenant = new Tenant { Id = input.Id ?? Guid.NewGuid(), Name = input.Name.Trim() };
        // A separate trusted scope permits provisioning a new tenant, without changing the HTTP tenant.
        await using var db = new DirectoryDbContext(dbOptions, new ProvisioningTenantContext(tenant.Id));
        var identity = ExternalIdentity.From(user)!;
        var profile = await DirectoryOperations.FindUserAsync(db, identity, cancellationToken);
        if (profile is null)
        {
            profile = new UserProfile { Issuer = identity.Issuer, Subject = identity.Subject, DisplayName = identity.Subject };
            db.Users.Add(profile);
        }
        var ownerRole = new Role { Name = "Owner", IsOwner = true };
        db.Tenants.Add(tenant);
        db.Roles.Add(ownerRole);
        db.Memberships.Add(new Membership
        {
            UserId = profile.Id, User = profile, Roles = [DirectoryOperations.Assignment(ownerRole)]
        });
        await db.SaveChangesAsync(cancellationToken);
        return Results.Created($"/api/tenants/{tenant.Id}", new TenantResponse(tenant.Id, tenant.Name, tenant.IsActive));
    }

    private static async Task<IResult> UpdateAsync(Guid id, UpdateTenantInput input, ClaimsPrincipal user,
        IOptions<ProvisioningOptions> options, DirectoryDbContext db, ITenantContext tenantContext,
        IUserAccessService accessService, CancellationToken cancellationToken)
    {
        var provisioningAdministrator = options.Value.Allows(user);
        if (!provisioningAdministrator)
        {
            if (tenantContext.TenantId != id) return Results.NotFound();
            var access = await accessService.GetAccessAsync(user, id, cancellationToken);
            if (!access.IsActive || !access.Permissions.Contains(DirectoryPermissions.TenantsManage)) return Results.Forbid();
        }
        // Serialize status changes with membership and role administration.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var tenant = await db.Tenants.FromSqlInterpolated($"SELECT * FROM directory.tenants WHERE \"Id\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (tenant is null) return Results.NotFound();
        // A request authorized before a concurrent disable must not restore the tenant after waiting for its lock.
        if (!provisioningAdministrator && !tenant.IsActive) return Results.Forbid();
        tenant.Name = input.Name.Trim();
        tenant.IsActive = input.IsActive;
        tenant.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Ok(new TenantResponse(tenant.Id, tenant.Name, tenant.IsActive));
    }

    private sealed record ProvisioningTenantContext(Guid? TenantId) : ITenantContext;
}
