using OpenNexus.Platform.Core.Security;
using Descriptor = OpenNexus.Platform.Core.Metadata.EntityMetadata;

namespace OpenNexus.Modules.__MODULE__;

public static class __ENTITY__Metadata
{
    public const string EntityType = "__MODULEID__.__ENTITYID__";

    public static Descriptor Create(PermissionDefinition readPermission) =>
        new(EntityType, "__MODULEID__", "__ENTITY__", readPermission.Name, Fields: [], Operations: []);
}
