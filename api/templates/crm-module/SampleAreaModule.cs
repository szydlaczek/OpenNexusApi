using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Platform.Core.Modules;

namespace OpenNexus.Modules.SampleArea;

public sealed class SampleAreaModule : IModule
{
    public string Id => "samplearea";

    public void RegisterServices(IServiceCollection services, IConfiguration configuration) { }

    public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
}
