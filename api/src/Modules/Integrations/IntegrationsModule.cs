using FluentValidation;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using OpenNexus.Modules.Integrations.Contracts;
using OpenNexus.Modules.Integrations.Features;
using OpenNexus.Modules.Integrations.Permissions;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.Modules;
using OpenNexus.Platform.Security;

namespace OpenNexus.Modules.Integrations;

public sealed class IntegrationsModule : IModule
{
    public string Id => "integrations";
    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        var connection = configuration.GetConnectionString("Postgres") ?? throw new InvalidOperationException("Configure ConnectionStrings:Postgres.");
        services.AddDbContext<IntegrationsDbContext>(o => o.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "integrations")));
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        var protection = services.AddDataProtection().SetApplicationName("OpenNexus.Webhooks.v1");
        if (configuration["Webhooks:KeyEncryptionCertificateThumbprint"] is { Length: > 0 } thumbprint)
            protection.ProtectKeysWithCertificate(thumbprint);
        else if (OperatingSystem.IsWindows()) protection.ProtectKeysWithDpapi();
        services.AddOptions<KeyManagementOptions>().Configure<IHostEnvironment>((options, environment) =>
        {
            var path = configuration["Webhooks:KeyRingPath"];
            if (!environment.IsDevelopment() && (string.IsNullOrWhiteSpace(path) ||
                !OperatingSystem.IsWindows() && string.IsNullOrWhiteSpace(configuration["Webhooks:KeyEncryptionCertificateThumbprint"])))
                throw new InvalidOperationException("Configure persistent Webhooks:KeyRingPath and signing-key encryption outside Development.");
            path = string.IsNullOrWhiteSpace(path) ? Path.Combine(environment.ContentRootPath, ".local", "webhook-keys") : Path.GetFullPath(path);
            options.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(path), NullLoggerFactory.Instance);
        }).ValidateOnStart();
        services.AddSingleton<WebhookSecrets>();
        services.AddSingleton<WebhookCatalog>();
        services.AddSingleton<IWebhookDns, WebhookDns>();
        services.AddSingleton<IWebhookConnector, WebhookConnector>();
        services.AddSingleton<IWebhookTransport, WebhookHttpTransport>();
        services.AddScoped<IntegrationJobQueue>();
        services.AddScoped<IValidator<EnqueueUserProbeCommand>, EnqueueUserProbeValidator>();
        services.AddScoped<IntegrationJobClaimer>();
        services.AddScoped<IntegrationJobCancellation>();
        services.AddScoped<WebhookAuthorization>();
        services.AddScoped<IRecordedChangeSubscriber, WebhookEventSubscriber>();
        services.AddScoped<WebhookDeliveryProcessor>();
        services.AddHostedService<WebhookWorker>();
        services.AddPermissions(WebhookPermissions.All);
        services.AddScoped<IValidator<CreateWebhookInput>, CreateWebhookValidator>();
        services.AddScoped<IValidator<UpdateWebhookInput>, UpdateWebhookValidator>();
        services.AddScoped<IValidator<WebhookVersionInput>, WebhookVersionValidator>();
        services.AddInputValidation<CreateWebhookCommand, CreateWebhookInput>();
        services.AddInputValidation<UpdateWebhookCommand, UpdateWebhookInput>();
        services.AddInputValidation<RotateWebhookCommand, WebhookVersionInput>();
        services.AddInputValidation<RetryWebhookDeliveryCommand, WebhookVersionInput>();
        services.AddScoped<IValidator<ListWebhooksQuery>, PagedRequestValidator<ListWebhooksQuery>>();
        services.AddScoped<IValidator<ListWebhookDeliveriesQuery>, ListWebhookDeliveriesValidator>();
        services.AddHealthChecks().AddCheck<IntegrationsDatabaseHealthCheck>("integrations-postgres", tags: ["ready"]);
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => WebhookEndpoints.Map(endpoints);
}
