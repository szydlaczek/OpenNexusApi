namespace OpenNexusApi.Development;

public static class DevelopmentDocumentation
{
    public static void MapDevelopmentDocumentation(this WebApplication app)
    {
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi().AllowAnonymous();
            app.MapSwaggerUI("swagger", options =>
            {
                options.DocumentTitle = "OpenNexus API";
                options.SwaggerEndpoint("../openapi/v1.json", "OpenNexus v1");
                options.EnableFilter();
                options.SupportedSubmitMethods();
            }).AllowAnonymous();
        }
    }
}
