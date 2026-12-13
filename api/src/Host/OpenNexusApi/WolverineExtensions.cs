using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Events;
using OpenNexus.Platform.Core.Modules;
using OpenNexus.Platform.Core.Security;
using Wolverine;
using Wolverine.Postgresql;
using Wolverine.RabbitMQ;
using JasperFx;
using OpenNexus.Platform.Events;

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
            options.Discovery.IncludeAssembly(typeof(RecordedChangeHandler).Assembly);
            options.PersistMessagesWithPostgresqlUsingNamedConnection("Postgres", "wolverine");
            options.AutoBuildMessageStorageOnStartup = builder.Environment.IsDevelopment() ? AutoCreate.CreateOrUpdate : AutoCreate.None;
            var rabbit = options.UseRabbitMqUsingNamedConnection("RabbitMq").DisableSystemRequestReplyQueueDeclaration();
            if (builder.Environment.IsDevelopment()) rabbit.AutoProvision();
            options.PublishMessage<RecordedChange>().ToRabbitQueue("opennexus.changes.v1").UseDurableOutbox();
            options.ListenToRabbitQueue("opennexus.changes.v1", queue => queue.IsDurable = true)
                .DeadLetterQueueing(new DeadLetterQueue("opennexus.changes.errors", DeadLetterQueueMode.WolverineStorage))
                .UseDurableInbox();
            // These services require their actual scoped DI registrations (EF factories, internal
            // implementations and validators). Keep Wolverine's general no-service-location policy.
            options.CodeGeneration.AlwaysUseServiceLocationFor<ICurrentUser>();
            options.CodeGeneration.AlwaysUseServiceLocationFor<IUserAccessService>();
            options.CodeGeneration.AlwaysUseServiceLocationFor<IMembershipAccessReader>();
            options.CodeGeneration.AlwaysUseServiceLocationFor<IAuditActor>();
            options.CodeGeneration.AlwaysUseServiceLocationFor<IEnumerable<IRecordedChangeSubscriber>>();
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
