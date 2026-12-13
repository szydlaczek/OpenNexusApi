using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
namespace OpenNexus.Modules.Integrations.Services;

public sealed class WebhookSecrets(IDataProtectionProvider provider)
{
    public string Generate() => "whsec_" + WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    private IDataProtector Protector(Guid tenant, Guid subscription) =>
        provider.CreateProtector("OpenNexus.Webhooks.v1", tenant.ToString("N"), subscription.ToString("N"));
    public string Protect(Guid tenant, Guid subscription, string secret) => Protector(tenant, subscription).Protect(secret);
    public string Unprotect(Guid tenant, Guid subscription, string value) => Protector(tenant, subscription).Unprotect(value);
    public static string Sign(string secret, string timestamp, string payload) =>
        "v1=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(timestamp + "." + payload)));
}
