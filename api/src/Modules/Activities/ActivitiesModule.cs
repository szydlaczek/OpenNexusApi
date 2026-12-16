using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Modules.Activities.Contracts;
using OpenNexus.Modules.Activities.Features;
using OpenNexus.Modules.Activities.Permissions;
using OpenNexus.Modules.Activities.Persistence;
using OpenNexus.Modules.Activities.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Modules;
using OpenNexus.Platform.Security;

namespace OpenNexus.Modules.Activities;

public sealed class ActivitiesModule : IModule
{
    public string Id => "activities";
    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres") ?? throw new InvalidOperationException("Configure ConnectionStrings:Postgres.");
        services.AddDbContext<ActivitiesDbContext>(options => options.UseNpgsql(connectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "activities")));
        services.AddScoped<IValidator<ActivityInput>, ActivityInputValidator>();
        services.AddScoped<IValidator<UpdateActivityInput>, UpdateActivityInputValidator>();
        services.AddInputValidation<CreateActivityCommand, ActivityInput>();
        services.AddInputValidation<UpdateActivityCommand, UpdateActivityInput>();
        services.AddScoped<IValidator<UpdateActivityBasicDetailsInput>, UpdateActivityBasicDetailsValidator>();
        services.AddInputValidation<UpdateActivityBasicDetailsCommand, UpdateActivityBasicDetailsInput>();
        services.AddScoped<IValidator<ListActivitiesQuery>, ListActivitiesValidator>();
        services.AddScoped<IValidator<CompleteActivityCommand>, CompleteActivityValidator>();
        services.AddScoped<IValidator<ReopenActivityCommand>, ReopenActivityValidator>();
        services.AddScoped<IValidator<DeleteActivityCommand>, DeleteActivityValidator>();
        services.AddScoped<ActivityReferencesGuard>();
        services.AddPermissions(ActivityPermissions.All, allowApiKey: true);
        services.AddSingleton(ActivitiesMetadata.Definition);
        services.AddHealthChecks().AddCheck<ActivitiesDatabaseHealthCheck>("activities-postgres", tags: ["ready"]);
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => ActivityEndpoints.Map(endpoints.MapGroup("/api/activities").WithTags("Activities"));
}
