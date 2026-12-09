using System.Text.Json;
using FluentValidation;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Features.DeleteCustomer;

namespace OpenNexus.Modules.Customers.Features;

public sealed class CustomerInputValidator : AbstractValidator<CustomerInput>
{
    public CustomerInputValidator()
    {
        RuleFor(input => input.Name).NotEmpty().MaximumLength(200);
        RuleFor(input => input.Email).MaximumLength(320).EmailAddress()
            .When(input => !string.IsNullOrEmpty(input.Email));
        RuleFor(input => input.Phone).MaximumLength(50);
        RuleFor(input => input.Status).Must(status => status is "Lead" or "Active" or "Inactive")
            .WithMessage("Status must be Lead, Active or Inactive.");
        RuleFor(input => input.CustomFields)
            .Must(fields => fields is null || fields.Value.ValueKind == JsonValueKind.Object)
            .WithMessage("CustomFields must be a JSON object.")
            .Must(fields => fields is null || fields.Value.GetRawText().Length <= 16_384)
            .WithMessage("CustomFields cannot exceed 16384 characters.");
    }
}

internal sealed class UpdateCustomerInputValidator : AbstractValidator<UpdateCustomerInput>
{
    public UpdateCustomerInputValidator(IValidator<CustomerInput> values)
    {
        RuleFor(input => input.ExpectedVersion).NotNull().GreaterThan(0);
        RuleFor(input => input.ToInput()).SetValidator(values).OverridePropertyName(string.Empty);
    }
}

internal sealed class DeleteCustomerValidator : AbstractValidator<DeleteCustomerCommand>
{
    public DeleteCustomerValidator() => RuleFor(input => input.ExpectedVersion).NotNull().GreaterThan(0);
}
