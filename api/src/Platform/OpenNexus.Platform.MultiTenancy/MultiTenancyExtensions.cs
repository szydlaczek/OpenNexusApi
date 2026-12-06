using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Platform.Core.MultiTenancy;

namespace OpenNexus.Platform.MultiTenancy;

public static class MultiTenancyExtensions
{
    public static IServiceCollection AddMultiTenancy(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ITenantContext, HttpTenantContext>();
        return services;
    }
}
