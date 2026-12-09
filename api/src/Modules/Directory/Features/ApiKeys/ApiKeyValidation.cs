using FluentValidation;
using OpenNexus.Modules.Directory.Contracts;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Directory.Features.ApiKeys;

internal sealed class CreateApiKeyValidator : AbstractValidator<CreateApiKeyInput>
{
    public CreateApiKeyValidator(PermissionCatalog catalog, TimeProvider time)
    {
        RuleFor(i => i.Name).NotEmpty().MaximumLength(200);
        RuleFor(i => i.Permissions).NotNull().Must(values => ApiKeyValidation.Grants(values, catalog)).WithMessage("Use distinct eligible API key permissions.");
        RuleFor(i => i.ExpiresAt).Must(value => ApiKeyValidation.Expiry(value, time)).WithMessage("Expiry must be future and within 365 days.");
    }
}
internal sealed class UpdateApiKeyValidator : AbstractValidator<UpdateApiKeyInput>
{
    public UpdateApiKeyValidator(PermissionCatalog catalog)
    {
        RuleFor(i => i.Name).NotEmpty().MaximumLength(200);
        RuleFor(i => i.Permissions).NotNull().Must(values => ApiKeyValidation.Grants(values, catalog)).WithMessage("Use distinct eligible API key permissions.");
        RuleFor(i => i.ExpectedVersion).NotNull().GreaterThan(0);
    }
}
internal sealed class RotateApiKeyValidator : AbstractValidator<RotateApiKeyInput>
{
    public RotateApiKeyValidator(TimeProvider time)
    {
        RuleFor(i => i.ExpectedVersion).NotNull().GreaterThan(0);
        RuleFor(i => i.ExpiresAt).Must(value => ApiKeyValidation.Expiry(value, time)).WithMessage("Expiry must be future and within 365 days.");
    }
}
internal sealed class RevokeApiKeyValidator : AbstractValidator<RevokeApiKeyInput>
{
    public RevokeApiKeyValidator() => RuleFor(i => i.ExpectedVersion).NotNull().GreaterThan(0);
}
internal static class ApiKeyValidation
{
    public static bool Grants(string[]? values, PermissionCatalog catalog) => values is null ||
        values.Length <= 1000 && values.Distinct(StringComparer.Ordinal).Count() == values.Length && values.All(catalog.ApiKeyPermissions.Contains);
    public static bool Expiry(DateTimeOffset value, TimeProvider time) => value > time.GetUtcNow() && value <= time.GetUtcNow().AddDays(365);
}
