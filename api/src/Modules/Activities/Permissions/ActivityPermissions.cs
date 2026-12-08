namespace OpenNexus.Modules.Activities.Permissions;

public static class ActivityPermissions
{
    public const string Read = "activities.read";
    public const string Create = "activities.create";
    public const string Update = "activities.update";
    public const string Delete = "activities.delete";
    public static readonly string[] All = [Read, Create, Update, Delete];
}
