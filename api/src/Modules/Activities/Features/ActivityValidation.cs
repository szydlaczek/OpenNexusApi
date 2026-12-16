using System.Text.Json;
using FluentValidation;
using OpenNexus.Modules.Activities.Contracts;
using OpenNexus.Platform.Application;

namespace OpenNexus.Modules.Activities.Features;

public sealed class ActivityInputValidator : AbstractValidator<ActivityInput>
{
    public ActivityInputValidator()
    {
        RuleFor(input => input.Subject).NotEmpty().MaximumLength(200);
        RuleFor(input => input.Description).MaximumLength(4000);
        RuleFor(input => input.Kind).Must(value => value is "Task" or "Note" or "Call" or "Meeting");
        RuleFor(input => input.Status).Must(value => value is "Planned" or "InProgress" or "Completed" or "Cancelled");
        RuleFor(input => input.CustomerId).NotEqual(Guid.Empty).When(input => input.CustomerId is not null);
        RuleFor(input => input.ContactId).NotEqual(Guid.Empty).When(input => input.ContactId is not null);
        RuleFor(input => input.ContactId).Null().When(input => input.CustomerId is not null).WithMessage("Link an activity to a customer or a contact, not both.");
        RuleFor(input => input.EndsAt).Must((input, end) => end is null || input.StartsAt is not null && end >= input.StartsAt)
            .WithMessage("End time requires a start and cannot precede it.");
        RuleFor(input => input.CustomFields).Must(fields => fields is null || fields.Value.ValueKind == JsonValueKind.Object)
            .WithMessage("CustomFields must be an object.")
            .Must(fields => fields is null || fields.Value.GetRawText().Length <= 16384).WithMessage("CustomFields cannot exceed 16384 characters.");
    }
}
public sealed class UpdateActivityInputValidator : AbstractValidator<UpdateActivityInput>
{
    public UpdateActivityInputValidator(IValidator<ActivityInput> values)
    {
        RuleFor(input => input.ExpectedVersion).GreaterThan(0);
        RuleFor(input => input.Values).NotNull().SetValidator(values).OverridePropertyName(string.Empty);
    }
}
public sealed class UpdateActivityBasicDetailsValidator : AbstractValidator<UpdateActivityBasicDetailsInput>
{
    public UpdateActivityBasicDetailsValidator()
    {
        RuleFor(input => input.ExpectedVersion).GreaterThan(0);
        RuleFor(input => input.Subject).NotEmpty().MaximumLength(200);
        RuleFor(input => input.Description).MaximumLength(4000);
    }
}
public sealed class ListActivitiesValidator : PagedRequestValidator<ListActivitiesQuery>
{
    public ListActivitiesValidator()
    {
        RuleFor(input => input.Search).MaximumLength(200);
        RuleFor(input => input.Kind).Must(value => value is null or "Task" or "Note" or "Call" or "Meeting");
        RuleFor(input => input.Status).Must(value => value is null or "Planned" or "InProgress" or "Completed" or "Cancelled");
        RuleFor(input => input.CustomerId).NotEqual(Guid.Empty).When(input => input.CustomerId is not null);
        RuleFor(input => input.ContactId).NotEqual(Guid.Empty).When(input => input.ContactId is not null);
        RuleFor(input => input.CustomField).NotEmpty().MaximumLength(64).When(input => input.CustomValue is not null);
        RuleFor(input => input.CustomValue).NotEmpty().MaximumLength(4098).When(input => input.CustomField is not null);
    }
}
public sealed class CompleteActivityValidator : AbstractValidator<CompleteActivityCommand>
{
    public CompleteActivityValidator() => RuleFor(input => input.ExpectedVersion).GreaterThan(0);
}
public sealed class ReopenActivityValidator : AbstractValidator<ReopenActivityCommand>
{
    public ReopenActivityValidator() => RuleFor(input => input.ExpectedVersion).GreaterThan(0);
}
public sealed class DeleteActivityValidator : AbstractValidator<DeleteActivityCommand>
{
    public DeleteActivityValidator() => RuleFor(input => input.ExpectedVersion).GreaterThan(0);
}
