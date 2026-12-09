using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Platform.Security;

internal sealed class ApiKeyAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, IApiKeyAuthenticator authenticator) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var headers = Request.Headers.Authorization;
        if (headers.Count != 1 || headers[0] is not { } value || !value.StartsWith("ApiKey ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.Fail("Invalid API key.");
        var credential = value[7..];
        if (credential.Length != 80) return AuthenticateResult.Fail("Invalid API key.");
        var identity = await authenticator.AuthenticateAsync(credential, Context.RequestAborted);
        return identity is null ? AuthenticateResult.Fail("Invalid API key.") :
            AuthenticateResult.Success(new AuthenticationTicket(ApiKeyPrincipal.Create(identity), Scheme.Name));
    }
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        Response.Headers.WWWAuthenticate = "ApiKey";
        return Task.CompletedTask;
    }
}
