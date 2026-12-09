using System.Text.Json;
using FluentValidation;
using OpenNexus.Modules.Sales.Contracts;
using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Modules.Sales.Features.Documents;
using OpenNexus.Modules.Sales.Features.Opportunities;
using OpenNexus.Modules.Sales.Features.Pipelines;
using OpenNexus.Platform.Application;

namespace OpenNexus.Modules.Sales.Features;

public static class SalesValidation
{
    public static bool Currency(string? value) => value is not null && SalesRules.Currencies.Contains(value.Trim().ToUpperInvariant());
    public static bool Json(JsonElement? value) => value is null || value.Value.ValueKind == JsonValueKind.Object && value.Value.GetRawText().Length <= 16384;
    public static bool QuoteStatus(string? value) => value is "Draft" or "Sent" or "Accepted" or "Rejected" or "Expired" or "Converted";
    public static bool OrderStatus(string? value) => value is "Draft" or "Confirmed" or "Completed" or "Cancelled";
}
public sealed class StageInputValidator : AbstractValidator<StageInput>
{
    public StageInputValidator()
    {
        RuleFor(v => v.Name).NotEmpty().MaximumLength(100);
        RuleFor(v => v.Probability).InclusiveBetween(0, 100);
        RuleFor(v => v.Id).NotEqual(Guid.Empty).When(v => v.Id is not null);
    }
}
public sealed class PipelineInputValidator : AbstractValidator<PipelineInput>
{
    public PipelineInputValidator()
    {
        RuleFor(v => v.Name).NotEmpty().MaximumLength(100);
        RuleFor(v => v.Stages).NotNull().Must(v => v is { Count: >= 1 and <= 30 }).WithMessage("Use 1-30 stages.");
        RuleForEach(v => v.Stages).NotNull().SetValidator(new StageInputValidator());
    }
}
public sealed class OpportunityInputValidator : AbstractValidator<OpportunityInput>
{
    public OpportunityInputValidator()
    {
        RuleFor(v => v.Title).NotEmpty().MaximumLength(200);
        RuleFor(v => v.Description).MaximumLength(4000);
        RuleFor(v => v.PipelineId).NotEmpty(); RuleFor(v => v.StageId).NotEmpty();
        RuleFor(v => v.CustomerId).NotEqual(Guid.Empty).When(v => v.CustomerId is not null);
        RuleFor(v => v.ContactId).NotEqual(Guid.Empty).When(v => v.ContactId is not null);
        RuleFor(v => v.CustomerId).NotNull().When(v => v.ContactId is not null).WithMessage("Select a customer before selecting a contact.");
        RuleFor(v => v.Amount).InclusiveBetween(0, 1_000_000_000_000m).Must(v => decimal.Round(v, 2) == v);
        RuleFor(v => v.Currency).Must(SalesValidation.Currency);
        RuleFor(v => v.CustomFields).Must(SalesValidation.Json).WithMessage("CustomFields must be an object up to 16384 characters.");
    }
}
public sealed class LineInputValidator : AbstractValidator<LineInput>
{
    public LineInputValidator()
    {
        RuleFor(v => v.Description).NotEmpty().MaximumLength(200);
        RuleFor(v => v.Quantity).InclusiveBetween(0.001m, 1_000_000m).Must(v => decimal.Round(v, 3) == v);
        RuleFor(v => v.UnitNetPrice).InclusiveBetween(0, 1_000_000_000m).Must(v => decimal.Round(v, 4) == v);
        RuleFor(v => v.DiscountPercent).InclusiveBetween(0, 100).Must(v => decimal.Round(v, 2) == v);
        RuleFor(v => v.TaxRate).InclusiveBetween(0, 100).Must(v => decimal.Round(v, 2) == v);
    }
}
public sealed class DocumentInputValidator : AbstractValidator<DocumentInput>
{
    public DocumentInputValidator()
    {
        RuleFor(v => v.Title).NotEmpty().MaximumLength(200);
        RuleFor(v => v.CustomerId).NotEmpty();
        RuleFor(v => v.OpportunityId).NotEqual(Guid.Empty).When(v => v.OpportunityId is not null);
        RuleFor(v => v.Currency).Must(SalesValidation.Currency);
        RuleFor(v => v.Lines).NotNull().Must(v => v is { Count: >= 1 and <= 100 }).WithMessage("Use 1-100 lines.");
        RuleForEach(v => v.Lines).NotNull().SetValidator(new LineInputValidator());
        RuleFor(v => v.CustomFields).Must(SalesValidation.Json).WithMessage("CustomFields must be an object up to 16384 characters.");
    }
}
public sealed class StatusInputValidator : AbstractValidator<StatusInput>
{
    public StatusInputValidator()
    {
        RuleFor(v => v.ExpectedVersion).GreaterThan(0);
        RuleFor(v => v.Status).NotEmpty().MaximumLength(20);
        RuleFor(v => v.Reason).MaximumLength(1000);
    }
}
public sealed class UpdatePipelineInputValidator : AbstractValidator<UpdatePipelineInput>
{
    public UpdatePipelineInputValidator(IValidator<PipelineInput> values)
    {
        RuleFor(v => v.ExpectedVersion).GreaterThan(0);
        RuleFor(v => v.Values).NotNull().SetValidator(values).OverridePropertyName(string.Empty);
    }
}
public sealed class UpdateOpportunityInputValidator : AbstractValidator<UpdateOpportunityInput>
{
    public UpdateOpportunityInputValidator(IValidator<OpportunityInput> values)
    {
        RuleFor(v => v.ExpectedVersion).GreaterThan(0);
        RuleFor(v => v.Values).NotNull().SetValidator(values).OverridePropertyName(string.Empty);
    }
}
public sealed class UpdateDocumentInputValidator : AbstractValidator<UpdateDocumentInput>
{
    public UpdateDocumentInputValidator(IValidator<DocumentInput> values)
    {
        RuleFor(v => v.ExpectedVersion).GreaterThan(0);
        RuleFor(v => v.Values).NotNull().SetValidator(values).OverridePropertyName(string.Empty);
    }
}
public sealed class ConvertQuoteInputValidator : AbstractValidator<ConvertQuoteInput>
{
    public ConvertQuoteInputValidator()
    {
        RuleFor(v => v.ExpectedVersion).GreaterThan(0);
        RuleFor(v => v.OrderCustomFields).Must(SalesValidation.Json).WithMessage("OrderCustomFields must be an object up to 16384 characters.");
    }
}
public sealed class DeletePipelineValidator : AbstractValidator<DeletePipelineCommand>
{
    public DeletePipelineValidator() => RuleFor(v => v.ExpectedVersion).GreaterThan(0);
}
public sealed class DeleteOpportunityValidator : AbstractValidator<DeleteOpportunityCommand>
{
    public DeleteOpportunityValidator() => RuleFor(v => v.ExpectedVersion).GreaterThan(0);
}
public sealed class DeleteDocumentValidator : AbstractValidator<DeleteDocumentCommand>
{
    public DeleteDocumentValidator() => RuleFor(v => v.ExpectedVersion).GreaterThan(0);
}
public sealed class ListPipelinesValidator : PagedRequestValidator<ListPipelinesQuery>
{
    public ListPipelinesValidator() => RuleFor(v => v.Search).MaximumLength(200);
}
public sealed class ListOpportunitiesValidator : PagedRequestValidator<ListOpportunitiesQuery>
{
    public ListOpportunitiesValidator()
    {
        RuleFor(v => v.ContactId).NotEqual(Guid.Empty).When(v => v.ContactId is not null);
        RuleFor(v => v.Search).MaximumLength(200);
        RuleFor(v => v.Status).Must(v => v is null or "Open" or "Won" or "Lost");
        RuleFor(v => v.Currency).Must(v => v is null || SalesValidation.Currency(v));
        RuleFor(v => v.CustomField).NotEmpty().MaximumLength(64).When(v => v.CustomValue is not null);
        RuleFor(v => v.CustomValue).NotEmpty().MaximumLength(4098).When(v => v.CustomField is not null);
    }
}
public sealed class ListDocumentsValidator : PagedRequestValidator<ListDocumentsQuery>
{
    public ListDocumentsValidator()
    {
        RuleFor(v => v.Search).MaximumLength(200);
        RuleFor(v => v.Status).Must((q, status) => status is null || (q.Kind == DocumentKind.Quote ? SalesValidation.QuoteStatus(status) : SalesValidation.OrderStatus(status)));
        RuleFor(v => v.CustomField).NotEmpty().MaximumLength(64).When(v => v.CustomValue is not null);
        RuleFor(v => v.CustomValue).NotEmpty().MaximumLength(4098).When(v => v.CustomField is not null);
    }
}
public sealed class OpportunityStatusValidator : AbstractValidator<OpportunityStatusCommand>
{
    public OpportunityStatusValidator() => RuleFor(v => v.Input.Status).Must(s => s is "Open" or "Won" or "Lost").When(v => v.Input is not null);
}
public sealed class DocumentStatusValidator : AbstractValidator<DocumentStatusCommand>
{
    public DocumentStatusValidator() => RuleFor(v => v.Input.Status).Must((q, s) => q.Kind == DocumentKind.Quote
        ? s != "Converted" && SalesValidation.QuoteStatus(s) : SalesValidation.OrderStatus(s)).When(v => v.Input is not null);
}
