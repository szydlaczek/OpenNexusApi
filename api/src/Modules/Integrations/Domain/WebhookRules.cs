using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Integrations.Domain;

public static class WebhookRules
{
    public static void Version(long current, long expected)
    {
        if (expected <= 0) throw new DomainException("invalid_version", "A positive expected version is required.", DomainFailure.InvalidValue);
        if (current != expected || current == long.MaxValue) throw new DomainException("stale_version", "Read the current version before changing this record.");
    }
    public static string Destination(string url)
    {
        if (!IsDestination(url)) throw new DomainException("invalid_webhook_url", "Use an HTTPS DNS destination on port 443, without credentials, query or fragment.", DomainFailure.InvalidValue);
        return new Uri(url).AbsoluteUri;
    }
    public static bool IsDestination(string? url) => url is { Length: > 0 and <= 2048 } &&
        !url.Any(char.IsControl) &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Port == 443 &&
        uri.AbsoluteUri.Length <= 2048 &&
        uri.HostNameType == UriHostNameType.Dns && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        !uri.IdnHost.TrimEnd('.').Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
        !uri.IdnHost.TrimEnd('.').EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) &&
        !uri.IdnHost.Contains('%');
    public static string[] Entities(IEnumerable<string> entities, IReadOnlyCollection<string> eligible)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var values = entities.ToArray();
        if (values.Length is < 1 or > 20 || values.Any(e => string.IsNullOrWhiteSpace(e) || !eligible.Contains(e)) ||
            values.Distinct(StringComparer.Ordinal).Count() != values.Length)
            throw new DomainException("invalid_webhook_entities", "Select distinct registered business entity types.", DomainFailure.InvalidValue);
        return values.Order(StringComparer.Ordinal).ToArray();
    }
}
