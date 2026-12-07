using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.Modules;
using OpenNexus.Platform.Core.Security;
using Wolverine;

namespace OpenNexusApi;

internal static class WolverineExtensions
{
    public static WebApplicationBuilder AddApplicationMessaging(this WebApplicationBuilder builder)
    {
        var registry = builder.Services.Single(service => service.ServiceType == typeof(ModuleRegistry)).ImplementationInstance as ModuleRegistry
            ?? throw new InvalidOperationException("Register application modules before configuring Wolverine.");
        builder.Host.UseWolverine(options =>
        {
            // Explicit pinning also isolates multiple WebApplicationFactory hosts in the same process.
            options.ApplicationAssembly = typeof(Program).Assembly;
            foreach (var assembly in registry.Modules.Select(module => module.GetType().Assembly).Distinct())
                options.Discovery.IncludeAssembly(assembly);
            // These services require their actual scoped DI registrations (EF factories, internal
            // implementations and validators). Keep Wolverine's general no-service-location policy.
            options.CodeGeneration.AlwaysUseServiceLocationFor<ICurrentUser>();
            options.CodeGeneration.AlwaysUseServiceLocationFor<IUserAccessService>();
            options.CodeGeneration.AlwaysUseServiceLocationFor<IEventBus>();
            foreach (var serviceType in builder.Services.Select(service => service.ServiceType).Distinct()
                .Where(type => typeof(DbContext).IsAssignableFrom(type) || typeof(DbContextOptions).IsAssignableFrom(type) ||
                    type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IValidator<>)))
            {
                // Resolve the collection as a whole: locating each IValidator<T> separately would
                // select the last registration repeatedly instead of preserving all validators.
                var locationType = serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(IValidator<>)
                    ? typeof(IEnumerable<>).MakeGenericType(serviceType) : serviceType;
                options.CodeGeneration.AlwaysUseServiceLocationFor(locationType);
            }
            options.Policies.Add<ApplicationRequestPolicy>();
        });
        return builder;
    }
}
