using OpenNexus.Platform.Core.Modules;
using OpenNexusApi;
using OpenNexusApi.Development;
using JasperFx;

var builder = WebApplication.CreateBuilder(args);
await builder.StartLocalInfrastructureAsync();
builder.Services.AddPlatform(builder.Configuration, builder.Environment);
builder.Services.AddModules(builder.Configuration);
builder.AddApplicationMessaging();

var app = builder.Build();
app.UsePlatform();
app.MapModules();
return await app.RunJasperFxCommands(args);

public partial class Program;
