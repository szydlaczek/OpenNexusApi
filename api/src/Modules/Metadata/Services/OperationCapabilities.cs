using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Metadata.Services;

internal static class OperationCapabilities
{
    public static IReadOnlyList<OperationCapabilityResponse> For(EntityMetadata entity, TenantAccess access) =>
        (entity.Operations ?? []).Select(operation => new OperationCapabilityResponse(operation.Key,
            operation.HttpMethod, operation.Route, operation.RequiredPermissions,
            Granted(operation.RequiredPermissions, access), operation.ExpectedVersionLocation,
            operation.AllowedRecordStatuses ?? [], operation.InitialStatuses ?? [], operation.Transitions ?? [],
            (operation.ConditionalPermissions ?? []).Select(condition => new ConditionalPermissionCapability(
                condition.Condition, condition.RequiredPermissions, Granted(condition.RequiredPermissions, access))).ToArray(),
            operation.Constraints ?? [])).ToArray();

    private static bool Granted(IReadOnlyList<string> permissions, TenantAccess access) =>
        access.IsActive && permissions.All(access.Permissions.Contains);
}
