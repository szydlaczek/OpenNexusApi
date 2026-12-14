using FluentValidation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.Modules;
using OpenNexus.Platform.Events;
using OpenNexus.Platform.MultiTenancy;
using OpenNexus.Platform.Security;
using OpenNexus.Platform.Application;
using Wolverine;
using OpenNexusApi.Operations;

namespace OpenNexusApi;

internal static class PlatformExtensions
{
    public static IServiceCollection AddPlatform(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddProblemDetails();
        services.AddExceptionHandler<PlatformExceptionHandler>();
        services.AddOpenApi();
        services.AddHealthChecks();
        services.AddMultiTenancy();
        services.AddPlatformSecurity(configuration, environment);
        services.AddOperations(configuration);
        services.AddScoped<IValidator<SearchQuery>, SearchValidator>();
        return services;
    }

    public static WebApplication UsePlatform(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
            app.UseHttpsRedirection();
        }
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapOperations();
        SearchEndpoint.Map(app);
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready")
        }).AllowAnonymous();
        app.MapGet("/api/modules", async (IMessageBus bus, CancellationToken ct) =>
            Results.Ok(await bus.InvokeAsync<IReadOnlyList<ModuleResponse>>(new GetModulesQuery(), ct))).RequireAuthorization();
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi().AllowAnonymous();
        }
        return app;
    }
}
