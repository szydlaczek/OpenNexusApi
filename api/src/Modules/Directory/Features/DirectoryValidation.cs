using FluentValidation;
using Microsoft.AspNetCore.Http;
using OpenNexus.Modules.Directory.Contracts;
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
    public UpdateTenantValidator() => RuleFor(input => input.Name).NotEmpty().MaximumLength(200);
}

internal sealed class ProfileValidator : AbstractValidator<ProfileInput>
{
    public ProfileValidator()
    {
        RuleFor(input => input.DisplayName).NotEmpty().MaximumLength(200);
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
    public UpdateMembershipValidator() => RuleFor(input => input.RoleIds).NotNull().Must(DirectoryValidation.ValidRoleIds)
        .WithMessage("Supply at most 100 distinct, nonempty role IDs.");
}

internal sealed class ValidationFilter<T>(IValidator<T> validator) : IEndpointFilter where T : class
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await validator.ValidateAsync(context.Arguments.OfType<T>().Single(), context.HttpContext.RequestAborted);
        return result.IsValid ? await next(context) : Results.ValidationProblem(result.ToDictionary());
    }
}

internal static class DirectoryValidation
{
    public static bool ValidPage(int page, int pageSize) => page is >= 1 and <= 1_000_000 && pageSize is >= 1 and <= 100;
    public static bool ValidRoleIds(Guid[]? ids) => ids is null ||
        ids.Length <= 100 && ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Length;
    public static IResult InvalidPage() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["pagination"] = ["Use page 1..1000000 and pageSize 1..100."]
    });
    public static IResult Conflict(string title) => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: title);
    public static IResult InvalidRoles() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["roleIds"] = ["Every role must belong to the current tenant."]
    });
}
