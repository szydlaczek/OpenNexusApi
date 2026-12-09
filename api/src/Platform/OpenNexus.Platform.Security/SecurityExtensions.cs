using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Platform.Security;

public static class SecurityExtensions
{
    public static IServiceCollection AddPlatformSecurity(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var bearer = configuration.GetSection("Authentication:Schemes:Bearer");
        if (!environment.IsDevelopment() &&
            (!Uri.TryCreate(bearer["Authority"], UriKind.Absolute, out var authority) ||
             authority.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(bearer["Audience"])))
        {
            throw new InvalidOperationException(
                "Configure an HTTPS Authentication:Schemes:Bearer:Authority and Audience outside Development.");
        }

        services.AddAuthentication("OpenNexusCredentials")
            .AddPolicyScheme("OpenNexusCredentials", "JWT or API key", options => options.ForwardDefaultSelector = context =>
                context.Request.Headers.Authorization.Any(value => value?.StartsWith("ApiKey", StringComparison.OrdinalIgnoreCase) == true)
                    ? "ApiKey" : JwtBearerDefaults.AuthenticationScheme)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>("ApiKey", _ => { })
            .AddJwtBearer(options =>
        {
            // The framework binds Authentication:Schemes:Bearer, including user-jwts secrets.
            options.MapInboundClaims = false;
            options.RequireHttpsMetadata = true;
            options.TokenValidationParameters.NameClaimType = "sub";
            options.TokenValidationParameters.RoleClaimType = "role";
        });
        services.AddSingleton<PermissionCatalog>();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        var activeMembershipPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser()
            .AddRequirements(new ActiveMembershipRequirement()).Build();
        services.AddAuthorizationBuilder()
            .AddPolicy(SecurityPolicies.AuthenticatedIdentity, policy => policy.RequireAuthenticatedUser()
                .RequireAssertion(context => ExternalIdentity.From(context.User) is not null && !ApiKeyPrincipal.IsMachine(context.User)))
            .SetDefaultPolicy(activeMembershipPolicy)
            .SetFallbackPolicy(activeMembershipPolicy);
        return services;
    }

    public static AuthorizationOptions AddPermission(this AuthorizationOptions options, string permission)
    {
        options.AddPolicy(permission, policy => policy
            .RequireAuthenticatedUser()
            .AddRequirements(new PermissionRequirement(permission)));
        return options;
    }

    public static IServiceCollection AddPermissions(this IServiceCollection services, IEnumerable<string> permissions, bool allowApiKey = false)
    {
        var names = permissions.ToArray();
        foreach (var name in names) services.AddSingleton(new PermissionDefinition(name, allowApiKey));
        services.AddAuthorization(options =>
        {
            foreach (var name in names) options.AddPermission(name);
        });
        return services;
    }
}
