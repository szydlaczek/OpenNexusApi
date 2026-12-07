namespace OpenNexus.Platform.Application;

public sealed record RequestAccess(bool RequiresActiveMembership, string? Permission = null);
public interface IApplicationRequest
{
    RequestAccess Access { get; }
}
public interface IApplicationRequest<out TResponse> : IApplicationRequest;

public abstract record IdentityRequest<TResponse> : IApplicationRequest<TResponse>
{
    public RequestAccess Access => new(false);
}

public abstract record MembershipRequest<TResponse> : IApplicationRequest<TResponse>
{
    public RequestAccess Access => new(true);
}

public abstract record PermissionRequest<TResponse> : IApplicationRequest<TResponse>
{
    private readonly string permission;
    protected PermissionRequest(string permission) => this.permission = permission;
    public RequestAccess Access => new(true, permission);
}

public interface IHasInput<out TInput> { TInput Input { get; } }
public interface IPagedRequest { int Page { get; } int PageSize { get; } }
public sealed class AuthenticationRequiredException : Exception;
public sealed class RequestAccessDeniedException : Exception;
