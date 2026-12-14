using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Features;
using OpenNexus.Modules.Customers.Features.CreateCustomer;
using OpenNexus.Modules.Customers.Features.DeleteCustomer;
using OpenNexus.Modules.Customers.Features.GetCustomers;
using OpenNexus.Modules.Customers.Features.UpdateCustomer;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Platform.Core.Modules;
using OpenNexus.Platform.Security;
using OpenNexus.Platform.Application;
using OpenNexus.Modules.Customers.PublicContracts;
using OpenNexus.Modules.Customers.Services;

namespace OpenNexus.Modules.Customers;

public sealed class CustomersModule : IModule
{
    public string Id => "customers";

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("Configure ConnectionStrings:Postgres.");
        services.AddDbContext<CustomersDbContext>(options => options.UseNpgsql(connectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "customers")));
        services.AddScoped<IValidator<CustomerInput>, CustomerInputValidator>();
        services.AddScoped<IValidator<UpdateCustomerInput>, UpdateCustomerInputValidator>();
        services.AddScoped<IValidator<DeleteCustomerCommand>, DeleteCustomerValidator>();
        services.AddInputValidation<CreateCustomerCommand, CustomerInput>();
        services.AddInputValidation<UpdateCustomerCommand, UpdateCustomerInput>();
        services.AddScoped<IValidator<ListCustomersQuery>, ListCustomersValidator>();
        services.AddHealthChecks().AddCheck<CustomersDatabaseHealthCheck>("customers-postgres", tags: ["ready"]);
        services.AddPermissions(CustomerPermissions.All, allowApiKey: true);
        services.AddSingleton(CustomerMetadata.Definition);
        services.AddScoped<ICustomerNameSearch, CustomerNameSearch>();
        services.AddScoped<IValidator<SearchCustomerNames>, SearchCustomerNamesValidator>();
        services.AddScoped<ICustomerLookup, CustomerLookup>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/customers").WithTags("Customers");
        GetCustomersEndpoint.Map(group);
        CreateCustomerEndpoint.Map(group);
        UpdateCustomerEndpoint.Map(group);
        DeleteCustomerEndpoint.Map(group);
    }
}
