using FluentValidation;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Modules.Sales.Contracts;
using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Modules.Sales.Features;
using OpenNexus.Modules.Sales.Features.Documents;
using OpenNexus.Modules.Sales.Features.Opportunities;
using OpenNexus.Modules.Sales.Features.Pipelines;
using OpenNexus.Modules.Sales.Permissions;
using OpenNexus.Modules.Sales.Persistence;
using OpenNexus.Modules.Sales.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Modules;
using OpenNexus.Platform.Security;

namespace OpenNexus.Modules.Sales;

public sealed class SalesModule : IModule
{
    public string Id => "sales";
    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        var connection = configuration.GetConnectionString("Postgres") ?? throw new InvalidOperationException("Configure ConnectionStrings:Postgres.");
        services.AddDbContext<SalesDbContext>(o => o.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "sales")));
        services.AddScoped<SalesOperations>();
        services.AddScoped<IValidator<PipelineInput>, PipelineInputValidator>();
        services.AddScoped<IValidator<OpportunityInput>, OpportunityInputValidator>();
        services.AddScoped<IValidator<DocumentInput>, DocumentInputValidator>();
        services.AddScoped<IValidator<StatusInput>, StatusInputValidator>();
        services.AddScoped<IValidator<UpdatePipelineInput>, UpdatePipelineInputValidator>();
        services.AddScoped<IValidator<UpdateOpportunityInput>, UpdateOpportunityInputValidator>();
        services.AddScoped<IValidator<UpdateDocumentInput>, UpdateDocumentInputValidator>();
        services.AddScoped<IValidator<ConvertQuoteInput>, ConvertQuoteInputValidator>();
        services.AddInputValidation<CreatePipelineCommand, PipelineInput>();
        services.AddInputValidation<UpdatePipelineCommand, UpdatePipelineInput>();
        services.AddInputValidation<CreateOpportunityCommand, OpportunityInput>();
        services.AddInputValidation<UpdateOpportunityCommand, UpdateOpportunityInput>();
        services.AddInputValidation<OpportunityStatusCommand, StatusInput>();
        services.AddInputValidation<CreateDocumentCommand, DocumentInput>();
        services.AddInputValidation<UpdateDocumentCommand, UpdateDocumentInput>();
        services.AddInputValidation<DocumentStatusCommand, StatusInput>();
        services.AddInputValidation<ConvertQuoteCommand, ConvertQuoteInput>();
        services.AddScoped<IValidator<OpportunityStatusCommand>, OpportunityStatusValidator>();
        services.AddScoped<IValidator<DocumentStatusCommand>, DocumentStatusValidator>();
        services.AddScoped<IValidator<DeletePipelineCommand>, DeletePipelineValidator>();
        services.AddScoped<IValidator<DeleteOpportunityCommand>, DeleteOpportunityValidator>();
        services.AddScoped<IValidator<DeleteDocumentCommand>, DeleteDocumentValidator>();
        services.AddScoped<IValidator<ListPipelinesQuery>, ListPipelinesValidator>();
        services.AddScoped<IValidator<ListOpportunitiesQuery>, ListOpportunitiesValidator>();
        services.AddScoped<IValidator<ListDocumentsQuery>, ListDocumentsValidator>();
        services.AddPermissions(SalesPermissions.All, allowApiKey: true);
        services.AddSingleton(SalesMetadata.Opportunity);
        services.AddSingleton(SalesMetadata.Document(DocumentKind.Quote));
        services.AddSingleton(SalesMetadata.Document(DocumentKind.Order));
        services.AddHealthChecks().AddCheck<SalesDatabaseHealthCheck>("sales-postgres", tags: ["ready"]);
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => SalesEndpoints.Map(endpoints);
}
