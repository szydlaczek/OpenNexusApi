using System.Text.Json;
using FluentValidation;
using OpenNexus.Modules.Contacts.Contracts;
using OpenNexus.Platform.Application;

namespace OpenNexus.Modules.Contacts.Features;

public sealed class ContactInputValidator : AbstractValidator<ContactInput>
{
    public ContactInputValidator()
    {
        RuleFor(input => input.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(input => input.LastName).NotEmpty().MaximumLength(100);
        RuleFor(input => input.Email).MaximumLength(320).EmailAddress().When(input => !string.IsNullOrEmpty(input.Email));
        RuleFor(input => input.Phone).MaximumLength(50);
        RuleFor(input => input.JobTitle).MaximumLength(100);
        RuleFor(input => input.CustomerId).NotEqual(Guid.Empty).When(input => input.CustomerId is not null);
        RuleFor(input => input.CustomFields).Must(fields => fields is null || fields.Value.ValueKind == JsonValueKind.Object)
            .WithMessage("CustomFields must be an object.")
            .Must(fields => fields is null || fields.Value.GetRawText().Length <= 16384).WithMessage("CustomFields cannot exceed 16384 characters.");
    }
}
public sealed class UpdateContactInputValidator : AbstractValidator<UpdateContactInput>
{
    public UpdateContactInputValidator(IValidator<ContactInput> values)
    {
        RuleFor(input => input.ExpectedVersion).GreaterThan(0);
        RuleFor(input => input.Values).NotNull().SetValidator(values).OverridePropertyName(string.Empty);
    }
}
public sealed class ListContactsValidator : PagedRequestValidator<ListContactsQuery>
{
    public ListContactsValidator()
    {
        RuleFor(input => input.Search).MaximumLength(200);
        RuleFor(input => input.CustomerId).NotEqual(Guid.Empty).When(input => input.CustomerId is not null);
        RuleFor(input => input.CustomField).NotEmpty().MaximumLength(64).When(input => input.CustomValue is not null);
        RuleFor(input => input.CustomValue).NotEmpty().MaximumLength(4098).When(input => input.CustomField is not null);
    }
}
public sealed class DeleteContactValidator : AbstractValidator<DeleteContactCommand>
{
    public DeleteContactValidator() => RuleFor(input => input.ExpectedVersion).GreaterThan(0);
}
