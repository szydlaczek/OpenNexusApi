namespace OpenNexus.Platform.Application;

public sealed record RequestAccess(bool RequiresActiveMembership, string? Permission = null, bool RequiresHumanIdentity = false);
public interface IApplicationRequest
{
    RequestAccess Access { get; }
}
public interface IApplicationRequest<out TResponse> : IApplicationRequest;

public abstract record IdentityRequest<TResponse> : IApplicationRequest<TResponse>
{
    public RequestAccess Access => new(false, RequiresHumanIdentity: true);
}

public abstract record MembershipRequest<TResponse> : IApplicationRequest<TResponse>
{
    public RequestAccess Access => new(true);
}

public abstract record PermissionRequest<TResponse> : IApplicationRequest<TResponse>
{
    private readonly string permission;
    protected PermissionRequest(string permission) => this.permission = permission;
    public virtual RequestAccess Access => new(true, permission);
}

public abstract record HumanPermissionRequest<TResponse>(string Permission) : PermissionRequest<TResponse>(Permission)
{
    public override RequestAccess Access => new(true, Permission, true);
}

public interface IHasInput<out TInput> { TInput Input { get; } }
public interface IPagedRequest { int Page { get; } int PageSize { get; } }
public sealed class AuthenticationRequiredException : Exception;
public sealed class RequestAccessDeniedException : Exception;
