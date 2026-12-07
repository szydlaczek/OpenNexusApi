namespace OpenNexus.Modules.Metadata.Permissions;

public static class MetadataPermissions
{
    public const string Read = "metadata.fields.read";
    public const string Create = "metadata.fields.create";
    public const string Update = "metadata.fields.update";
    public const string Delete = "metadata.fields.delete";
    public static readonly string[] All = [Read, Create, Update, Delete];
}
