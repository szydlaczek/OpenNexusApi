using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Modules.Contacts.Contracts;
using OpenNexus.Modules.Contacts.Features;
using OpenNexus.Modules.Contacts.Permissions;
using OpenNexus.Modules.Contacts.Persistence;
using OpenNexus.Modules.Contacts.PublicContracts;
using OpenNexus.Modules.Contacts.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Modules;
using OpenNexus.Platform.Security;

namespace OpenNexus.Modules.Contacts;

public sealed class ContactsModule : IModule
{
    public string Id => "contacts";
    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres") ?? throw new InvalidOperationException("Configure ConnectionStrings:Postgres.");
        services.AddDbContext<ContactsDbContext>(options => options.UseNpgsql(connectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "contacts")));
        services.AddScoped<IValidator<ContactInput>, ContactInputValidator>();
        services.AddScoped<IValidator<UpdateContactInput>, UpdateContactInputValidator>();
        services.AddInputValidation<CreateContactCommand, ContactInput>();
        services.AddInputValidation<UpdateContactCommand, UpdateContactInput>();
        services.AddScoped<IValidator<ListContactsQuery>, ListContactsValidator>();
        services.AddScoped<IValidator<DeleteContactCommand>, DeleteContactValidator>();
        services.AddScoped<ContactReferencesGuard>();
        services.AddScoped<IContactNameSearch, ContactNameSearch>();
        services.AddScoped<IValidator<SearchContactNames>, SearchContactNamesValidator>();
        services.AddScoped<IContactLookup, ContactLookup>();
        services.AddPermissions(ContactPermissions.All, allowApiKey: true);
        services.AddSingleton(ContactsMetadata.Definition);
        services.AddHealthChecks().AddCheck<ContactsDatabaseHealthCheck>("contacts-postgres", tags: ["ready"]);
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => ContactEndpoints.Map(endpoints.MapGroup("/api/contacts").WithTags("Contacts"));
}
