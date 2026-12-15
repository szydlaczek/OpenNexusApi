using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using OpenNexusApi.Development;

namespace OpenNexusApi.Tests.Integration;

public sealed class SwaggerEnvironmentTests
{
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Documentation_registers_no_routes_outside_development(string environment)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        await using var app = builder.Build();
        app.MapDevelopmentDocumentation();
        Assert.Empty(((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints));
    }
}
