using FluentValidation;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Features;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexus.Modules.Metadata.Persistence;
using OpenNexus.Modules.Metadata.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.Modules;
using OpenNexus.Platform.Security;

namespace OpenNexus.Modules.Metadata;

public sealed class MetadataModule : IModule
{
    public string Id => "metadata";
    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres") ?? throw new InvalidOperationException("Configure ConnectionStrings:Postgres.");
        services.AddDbContext<MetadataDbContext>(options => options.UseNpgsql(connectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "metadata")));
        services.AddSingleton<EntityMetadataRegistry>();
        services.AddScoped<ICustomFieldService, CustomFieldService>();
        services.AddScoped<FieldDefinitionAccess>();
        services.AddScoped<IValidator<GetEntityOperationsQuery>, GetEntityOperationsValidator>();
        services.AddScoped<IValidator<CreateFieldInput>, CreateFieldValidator>();
        services.AddScoped<IValidator<UpdateFieldInput>, UpdateFieldValidator>();
        services.AddInputValidation<CreateFieldCommand, CreateFieldInput>();
        services.AddInputValidation<UpdateFieldCommand, UpdateFieldInput>();
        services.AddScoped<IValidator<ListFieldsQuery>, ListFieldsValidator>();
        services.AddScoped<IValidator<ArchiveFieldCommand>, ArchiveFieldValidator>();
        services.AddPermissions(MetadataPermissions.All, allowApiKey: true);
        services.AddHealthChecks().AddCheck<MetadataDatabaseHealthCheck>("metadata-postgres", tags: ["ready"]);
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => MetadataEndpoints.Map(endpoints);
}
