using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenNexus.Platform.Core.MultiTenancy;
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

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            // The framework binds Authentication:Schemes:Bearer, including user-jwts secrets.
            options.MapInboundClaims = false;
            options.RequireHttpsMetadata = true;
            options.TokenValidationParameters.NameClaimType = "sub";
            options.TokenValidationParameters.RoleClaimType = "role";
        });
        services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser().Build());
        return services;
    }

    public static AuthorizationOptions AddPermission(this AuthorizationOptions options, string permission)
    {
        options.AddPolicy(permission, policy => policy
            .RequireAuthenticatedUser()
            .RequireClaim(PlatformClaims.Permission, permission)
            .RequireAssertion(context => context.Resource is Microsoft.AspNetCore.Http.HttpContext http &&
                http.RequestServices.GetRequiredService<ITenantContext>().TenantId is { } id && id != Guid.Empty));
        return options;
    }
}
