namespace OpenNexus.Platform.Domain;

public enum DomainFailure { InvalidValue, RuleConflict, AccessDenied }

public sealed class DomainException(string code, string message, DomainFailure failure = DomainFailure.RuleConflict)
    : Exception(message)
{
    public string Code { get; } = code;
    public DomainFailure Failure { get; } = failure;
}

public static class DomainRules
{
    public static string Text(string? value, int maximumLength, string field)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximumLength)
            throw new DomainException("invalid_" + field, $"{field} must be nonempty and at most {maximumLength} characters.", DomainFailure.InvalidValue);
        return value.Trim();
    }

    public static Guid Identifier(Guid value, string field)
    {
        if (value == Guid.Empty) throw new DomainException("invalid_" + field, $"{field} cannot be empty.", DomainFailure.InvalidValue);
        return value;
    }
}
