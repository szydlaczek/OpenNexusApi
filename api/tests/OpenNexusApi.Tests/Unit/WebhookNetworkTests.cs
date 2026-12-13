using System.Net;
using OpenNexus.Modules.Integrations.Services;
namespace OpenNexusApi.Tests.Unit;

public sealed class WebhookNetworkTests
{
    [Theory]
    [InlineData("0.0.0.0")][InlineData("10.2.3.4")][InlineData("100.64.0.1")][InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")][InlineData("172.31.0.1")][InlineData("192.168.1.1")][InlineData("192.0.0.1")]
    [InlineData("192.0.2.1")][InlineData("198.18.0.1")][InlineData("198.51.100.1")][InlineData("203.0.113.1")]
    [InlineData("224.0.0.1")][InlineData("255.255.255.255")][InlineData("::1")][InlineData("::")]
    [InlineData("fc00::1")][InlineData("fe80::1")][InlineData("ff02::1")][InlineData("::ffff:8.8.8.8")]
    [InlineData("64:ff9b::0808:0808")][InlineData("2001::1")][InlineData("2001:db8::1")][InlineData("2002:0808:0808::1")][InlineData("3fff::1")]
    [InlineData("3ffe::1")]
    public void Non_public_and_transition_addresses_are_rejected(string ip) => Assert.False(WebhookNetworkPolicy.IsPublic(IPAddress.Parse(ip)));
    [Theory]
    [InlineData("8.8.8.8")][InlineData("1.1.1.1")][InlineData("2606:4700:4700::1111")]
    public void Public_addresses_are_eligible(string ip) => Assert.True(WebhookNetworkPolicy.IsPublic(IPAddress.Parse(ip)));
    [Fact]
    public async Task Every_connection_resolves_again_checks_all_answers_and_connects_only_to_validated_numeric_addresses()
    {
        var dns = new ControlledDns(); var connector = new ControlledConnector();
        var transport = new WebhookHttpTransport(dns, connector);
        using var connected = await transport.ConnectAsync("receiver.example", 443, default);
        Assert.Equal("8.8.8.8", Assert.Single(connector.Addresses).ToString());
        dns.Addresses = [IPAddress.Parse("8.8.8.8"), IPAddress.Loopback];
        await Assert.ThrowsAsync<WebhookDestinationBlockedException>(async () => await transport.ConnectAsync("receiver.example", 443, default));
        Assert.Single(connector.Addresses); Assert.Equal(2, dns.Calls);
        using var handler = transport.CreateHandler();
        Assert.False(handler.AllowAutoRedirect); Assert.False(handler.UseProxy); Assert.False(handler.UseCookies);
        Assert.Null(handler.Credentials); Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);
        Assert.Equal(0, handler.MaxResponseDrainSize);
        var rejected = await transport.SendAsync(new("http://localhost", "{}", Guid.NewGuid(), Guid.NewGuid(), "0", "signature"), default);
        Assert.Equal("DestinationBlocked", rejected.Error); Assert.Single(connector.Addresses);
    }
    private sealed class ControlledDns : IWebhookDns
    {
        public IPAddress[] Addresses { get; set; } = [IPAddress.Parse("8.8.8.8")];
        public int Calls { get; private set; }
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) { Calls++; return Task.FromResult(Addresses); }
    }
    private sealed class ControlledConnector : IWebhookConnector
    {
        public List<IPAddress> Addresses { get; } = [];
        public ValueTask<Stream> ConnectAsync(IPAddress address, int port, CancellationToken ct)
        { Assert.Equal(443, port); Addresses.Add(address); return ValueTask.FromResult<Stream>(new MemoryStream()); }
    }
}
