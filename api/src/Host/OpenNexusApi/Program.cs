using OpenNexus.Platform.Core.Modules;
using OpenNexusApi;
using OpenNexusApi.Development;

var builder = WebApplication.CreateBuilder(args);
await builder.StartLocalInfrastructureAsync();
builder.Services.AddPlatform(builder.Configuration, builder.Environment);
builder.Services.AddModules(builder.Configuration);
builder.AddApplicationMessaging();

var app = builder.Build();
app.UsePlatform();
app.MapModules();
app.Run();

public partial class Program;
