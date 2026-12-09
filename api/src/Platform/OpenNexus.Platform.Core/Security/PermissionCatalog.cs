namespace OpenNexus.Platform.Core.Security;

public sealed record PermissionDefinition(string Name, bool AllowApiKey = false);

public sealed class PermissionCatalog
{
    public IReadOnlyList<string> All { get; }
    public IReadOnlyList<string> ApiKeyPermissions { get; }

    public PermissionCatalog(IEnumerable<PermissionDefinition> definitions)
    {
        var values = definitions.ToArray();
        var names = values.Select(definition => definition.Name).Order(StringComparer.Ordinal).ToArray();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw new InvalidOperationException("Permission names must be unique across modules.");
        All = Array.AsReadOnly(names);
        ApiKeyPermissions = Array.AsReadOnly(values.Where(d => d.AllowApiKey).Select(d => d.Name).Order(StringComparer.Ordinal).ToArray());
    }

    public bool Contains(string permission) => All.Contains(permission, StringComparer.Ordinal);
}

public static class SecurityPolicies
{
    public const string AuthenticatedIdentity = "platform.authenticated-identity";
}
