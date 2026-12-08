using FluentValidation;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Modules.Directory.Features.Roles;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Features;

internal sealed class CreateTenantValidator : AbstractValidator<CreateTenantInput>
{
    public CreateTenantValidator()
    {
        RuleFor(input => input.Name).NotEmpty().MaximumLength(200);
        RuleFor(input => input.Id).Must(id => id is null || id != Guid.Empty);
    }
}

internal sealed class UpdateTenantValidator : AbstractValidator<UpdateTenantInput>
{
    public UpdateTenantValidator()
    {
        RuleFor(input => input.Name).NotEmpty().MaximumLength(200);
        RuleFor(input => input.ExpectedVersion).NotNull().GreaterThan(0);
    }
}

internal sealed class ProfileValidator : AbstractValidator<ProfileInput>
{
    public ProfileValidator()
    {
        RuleFor(input => input.DisplayName).NotEmpty().MaximumLength(200);
        RuleFor(input => input.ExpectedVersion).NotNull().GreaterThanOrEqualTo(0);
        RuleFor(input => input.Email).MaximumLength(320).EmailAddress().When(input => !string.IsNullOrEmpty(input.Email));
    }
}

internal sealed class RoleValidator : AbstractValidator<RoleInput>
{
    public RoleValidator(PermissionCatalog catalog)
    {
        RuleFor(input => input.Name).NotEmpty().MaximumLength(100)
            .Must(name => !string.Equals(name?.Trim(), "Owner", StringComparison.OrdinalIgnoreCase))
            .WithMessage("Owner is a reserved system role name.");
        RuleFor(input => input.Permissions).NotNull()
            .Must(values => values is null || values.Length <= 1000 && values.Distinct(StringComparer.Ordinal).Count() == values.Length)
            .WithMessage("Supply at most 1000 distinct permissions.");
        RuleForEach(input => input.Permissions).Must(value => value is not null && catalog.Contains(value))
            .WithMessage("Unknown permission.");
    }
}

internal sealed class CreateMembershipValidator : AbstractValidator<CreateMembershipInput>
{
    public CreateMembershipValidator()
    {
        RuleFor(input => input.Issuer).NotEmpty().MaximumLength(512);
        RuleFor(input => input.Subject).NotEmpty().MaximumLength(256);
        RuleFor(input => input.DisplayName).NotEmpty().MaximumLength(200);
        RuleFor(input => input.RoleIds).NotNull().Must(DirectoryValidation.ValidRoleIds)
            .WithMessage("Supply at most 100 distinct, nonempty role IDs.");
    }
}

internal sealed class UpdateMembershipValidator : AbstractValidator<UpdateMembershipInput>
{
    public UpdateMembershipValidator()
    {
        RuleFor(input => input.RoleIds).NotNull().Must(DirectoryValidation.ValidRoleIds)
            .WithMessage("Supply at most 100 distinct, nonempty role IDs.");
        RuleFor(input => input.ExpectedVersion).NotNull().GreaterThan(0);
    }
}

internal static class DirectoryValidation
{
    public static bool ValidRoleIds(Guid[]? ids) => ids is null ||
        ids.Length <= 100 && ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Length;
}

internal sealed class UpdateRoleValidator : AbstractValidator<UpdateRoleInput>
{
    public UpdateRoleValidator(IValidator<RoleInput> values)
    {
        RuleFor(input => input.ExpectedVersion).NotNull().GreaterThan(0);
        RuleFor(input => new RoleInput(input.Name, input.Permissions)).SetValidator(values).OverridePropertyName(string.Empty);
    }
}
internal sealed class DeleteRoleValidator : AbstractValidator<DeleteRoleCommand>
{
    public DeleteRoleValidator() => RuleFor(input => input.ExpectedVersion).NotNull().GreaterThan(0);
}
