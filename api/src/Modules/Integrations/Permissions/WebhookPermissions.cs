namespace OpenNexus.Modules.Integrations.Permissions;
public static class WebhookPermissions
{
    public const string Read = "integrations.webhooks.read";
    public const string Manage = "integrations.webhooks.manage";
    public static readonly string[] All = [Read, Manage];
}
