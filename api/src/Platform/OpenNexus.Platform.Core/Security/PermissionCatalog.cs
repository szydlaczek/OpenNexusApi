namespace OpenNexus.Platform.Core.Security;

public sealed record PermissionDefinition(string Name);

public sealed class PermissionCatalog
{
    public IReadOnlyList<string> All { get; }

    public PermissionCatalog(IEnumerable<PermissionDefinition> definitions)
    {
        var names = definitions.Select(definition => definition.Name).Order(StringComparer.Ordinal).ToArray();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw new InvalidOperationException("Permission names must be unique across modules.");
        All = Array.AsReadOnly(names);
    }

    public bool Contains(string permission) => All.Contains(permission, StringComparer.Ordinal);
}

public static class SecurityPolicies
{
    public const string AuthenticatedIdentity = "platform.authenticated-identity";
}
