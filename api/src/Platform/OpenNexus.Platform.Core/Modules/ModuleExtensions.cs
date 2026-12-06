using System.Reflection;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace OpenNexus.Platform.Core.Modules;

public static class ModuleExtensions
{
    public static IServiceCollection AddModules(
        this IServiceCollection services, IConfiguration configuration)
    {
        // Project references copy module assemblies to the host output directory.
        var modules = Directory.EnumerateFiles(AppContext.BaseDirectory, "OpenNexus.Modules.*.dll")
            .Order(StringComparer.Ordinal)
            .Select(Assembly.LoadFrom)
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IModule).IsAssignableFrom(type))
            .Select(type => (IModule)Activator.CreateInstance(type)!)
            .OrderBy(module => module.Id, StringComparer.Ordinal)
            .ToArray();

        var duplicate = modules.GroupBy(module => module.Id).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Duplicate module ID: {duplicate.Key}.");
        }

        foreach (var module in modules)
        {
            module.RegisterServices(services, configuration);
        }

        services.AddSingleton(new ModuleRegistry(Array.AsReadOnly(modules)));
        return services;
    }

    public static IEndpointRouteBuilder MapModules(this IEndpointRouteBuilder endpoints)
    {
        foreach (var module in endpoints.ServiceProvider.GetRequiredService<ModuleRegistry>().Modules)
        {
            module.MapEndpoints(endpoints);
        }

        return endpoints;
    }
}
