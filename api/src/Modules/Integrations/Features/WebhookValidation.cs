using FluentValidation;
using OpenNexus.Modules.Integrations.Contracts;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Application;
namespace OpenNexus.Modules.Integrations.Features;

internal sealed class CreateWebhookValidator : AbstractValidator<CreateWebhookInput>
{
    public CreateWebhookValidator(WebhookCatalog catalog)
    {
        RuleFor(i => i.Name).NotEmpty().MaximumLength(200);
        RuleFor(i => i.Url).Must(WebhookRules.IsDestination).WithMessage("Use an HTTPS DNS destination without credentials, query or fragment.");
        RuleFor(i => i.EntityTypes).NotNull().Must(values => values is null || values.Length is > 0 and <= 20 &&
            values.Distinct(StringComparer.Ordinal).Count() == values.Length && values.All(catalog.Types.Contains)).WithMessage("Select distinct registered business entity types.");
    }
}
internal sealed class UpdateWebhookValidator : AbstractValidator<UpdateWebhookInput>
{
    public UpdateWebhookValidator(IValidator<CreateWebhookInput> create)
    {
        RuleFor(i => new CreateWebhookInput(i.Name, i.Url, i.EntityTypes)).SetValidator(create);
        RuleFor(i => i.ExpectedVersion).NotNull().GreaterThan(0);
    }
}
internal sealed class WebhookVersionValidator : AbstractValidator<WebhookVersionInput>
{
    public WebhookVersionValidator() => RuleFor(i => i.ExpectedVersion).NotNull().GreaterThan(0);
}
internal sealed class ListWebhookDeliveriesValidator : AbstractValidator<ListWebhookDeliveriesQuery>
{
    public ListWebhookDeliveriesValidator()
    {
        Include(new PagedRequestValidator<ListWebhookDeliveriesQuery>());
        RuleFor(q => q.State).Must(s => s is null or "Pending" or "Succeeded" or "Failed" or "Suspended");
        RuleFor(q => q.SubscriptionId).Must(id => id is null || id != Guid.Empty);
    }
}
