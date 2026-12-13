using FluentValidation;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenNexus.Modules.Directory.Features.ApiKeys;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Features;
using OpenNexus.Modules.Directory.Features.Memberships;
using OpenNexus.Modules.Directory.Features.Profile;
using OpenNexus.Modules.Directory.Features.Roles;
using OpenNexus.Modules.Directory.Features.Tenants;
using OpenNexus.Modules.Directory.Permissions;
using OpenNexus.Modules.Directory.Persistence;
using OpenNexus.Modules.Directory.Services;
using OpenNexus.Platform.Core.Modules;
using OpenNexus.Platform.Core.Security;
using OpenNexus.Platform.Security;
using OpenNexus.Platform.Application;

namespace OpenNexus.Modules.Directory;

public sealed class DirectoryModule : IModule
{
    public string Id => "directory";

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("Configure ConnectionStrings:Postgres.");
        services.AddDbContext<DirectoryDbContext>(options => options.UseNpgsql(connectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "directory")));
        services.Configure<ProvisioningOptions>(configuration.GetSection("Directory"));
        services.AddScoped<IUserAccessService, DirectoryAccessService>();
        services.AddScoped<IMembershipAccessReader, MembershipAccessReader>();
        services.AddScoped<DirectoryOperations>();
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddScoped<IApiKeyAuthenticator, DirectoryApiKeyAuthenticator>();
        services.AddScoped<ApiKeyAdministration>();
        services.AddScoped<IValidator<CreateApiKeyInput>, CreateApiKeyValidator>();
        services.AddScoped<IValidator<UpdateApiKeyInput>, UpdateApiKeyValidator>();
        services.AddScoped<IValidator<RotateApiKeyInput>, RotateApiKeyValidator>();
        services.AddScoped<IValidator<RevokeApiKeyInput>, RevokeApiKeyValidator>();
        services.AddInputValidation<CreateApiKeyCommand, CreateApiKeyInput>();
        services.AddInputValidation<UpdateApiKeyCommand, UpdateApiKeyInput>();
        services.AddInputValidation<RotateApiKeyCommand, RotateApiKeyInput>();
        services.AddInputValidation<RevokeApiKeyCommand, RevokeApiKeyInput>();
        services.AddScoped<IValidator<ListApiKeysQuery>, PagedRequestValidator<ListApiKeysQuery>>();
        services.AddPermissions(DirectoryPermissions.All);
        services.AddScoped<IValidator<CreateTenantInput>, CreateTenantValidator>();
        services.AddScoped<IValidator<UpdateTenantInput>, UpdateTenantValidator>();
        services.AddScoped<IValidator<ProfileInput>, ProfileValidator>();
        services.AddScoped<IValidator<RoleInput>, RoleValidator>();
        services.AddScoped<IValidator<UpdateRoleInput>, UpdateRoleValidator>();
        services.AddScoped<IValidator<DeleteRoleCommand>, DeleteRoleValidator>();
        services.AddScoped<IValidator<CreateMembershipInput>, CreateMembershipValidator>();
        services.AddScoped<IValidator<UpdateMembershipInput>, UpdateMembershipValidator>();
        services.AddInputValidation<CreateTenantCommand, CreateTenantInput>();
        services.AddInputValidation<UpdateTenantCommand, UpdateTenantInput>();
        services.AddInputValidation<UpdateProfileCommand, ProfileInput>();
        services.AddInputValidation<CreateRoleCommand, RoleInput>();
        services.AddInputValidation<UpdateRoleCommand, UpdateRoleInput>();
        services.AddInputValidation<CreateMembershipCommand, CreateMembershipInput>();
        services.AddInputValidation<UpdateMembershipCommand, UpdateMembershipInput>();
        services.AddScoped<IValidator<ListTenantsQuery>, PagedRequestValidator<ListTenantsQuery>>();
        services.AddScoped<IValidator<ListRolesQuery>, PagedRequestValidator<ListRolesQuery>>();
        services.AddScoped<IValidator<ListMembershipsQuery>, PagedRequestValidator<ListMembershipsQuery>>();
        services.AddHealthChecks().AddCheck<DirectoryDatabaseHealthCheck>("directory-postgres", tags: ["ready"]);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ProfileEndpoints.Map(endpoints);
        TenantEndpoints.Map(endpoints);
        RoleEndpoints.Map(endpoints);
        MembershipEndpoints.Map(endpoints);
        ApiKeyEndpoints.Map(endpoints);
    }
}
