using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenNexus.Modules.Integrations.Domain;

namespace OpenNexus.Modules.Integrations.Services;

public sealed record WebhookPacket(string Url, string Payload, Guid EventId, Guid DeliveryId, string Timestamp, string Signature)
{
    public override string ToString() => $"WebhookPacket {{ DeliveryId = {DeliveryId} }}";
}
public sealed record WebhookHttpResult(int? Status, string? Error);
public interface IWebhookTransport { Task<WebhookHttpResult> SendAsync(WebhookPacket packet, CancellationToken ct); }
public interface IWebhookDns { Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct); }
public interface IWebhookConnector { ValueTask<Stream> ConnectAsync(IPAddress address, int port, CancellationToken ct); }
public sealed class WebhookDns : IWebhookDns
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Dns.GetHostAddressesAsync(host, ct);
}
public sealed class WebhookConnector : IWebhookConnector
{
    public async ValueTask<Stream> ConnectAsync(IPAddress address, int port, CancellationToken ct)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try { await socket.ConnectAsync(new IPEndPoint(address, port), ct); return new NetworkStream(socket, ownsSocket: true); }
        catch { socket.Dispose(); throw; }
    }
}
public sealed class WebhookDestinationBlockedException : Exception;
public static class WebhookNetworkPolicy
{
    private static readonly IPNetwork[] DeniedV4 = new[] { "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8",
        "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16",
        "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/4", "240.0.0.0/4" }.Select(IPNetwork.Parse).ToArray();
    private static readonly IPNetwork GlobalV6 = IPNetwork.Parse("2000::/3");
    private static readonly IPNetwork[] DeniedV6 = new[] { "2001::/23", "2001:db8::/32", "2002::/16", "3ffe::/16", "3fff::/20" }.Select(IPNetwork.Parse).ToArray();
    public static bool IsPublic(IPAddress address) => address.AddressFamily == AddressFamily.InterNetwork
        ? !DeniedV4.Any(n => n.Contains(address))
        : address.AddressFamily == AddressFamily.InterNetworkV6 && !address.IsIPv4MappedToIPv6 && address.ScopeId == 0 &&
          GlobalV6.Contains(address) && !DeniedV6.Any(n => n.Contains(address));
}
public sealed class WebhookHttpTransport(IWebhookDns dns, IWebhookConnector connector) : IWebhookTransport
{
    // One connection per attempt: no stale DNS pools, redirect/proxy/cookie/credential forwarding or HttpClient logging.
    public SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false, Credentials = null, PreAuthenticate = false,
        MaxResponseHeadersLength = 16, MaxResponseDrainSize = 0, ConnectTimeout = TimeSpan.FromSeconds(10),
        ConnectCallback = (context, ct) => ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, ct)
    };
    public async ValueTask<Stream> ConnectAsync(string host, int port, CancellationToken ct)
    {
        if (port != 443) throw new WebhookDestinationBlockedException();
        var addresses = await dns.ResolveAsync(host, ct);
        if (addresses.Length == 0 || addresses.Any(a => !WebhookNetworkPolicy.IsPublic(a))) throw new WebhookDestinationBlockedException();
        foreach (var address in addresses)
        {
            try { return await connector.ConnectAsync(address, port, ct); }
            catch (SocketException) { }
        }
        throw new SocketException((int)SocketError.HostUnreachable);
    }
    public async Task<WebhookHttpResult> SendAsync(WebhookPacket packet, CancellationToken ct)
    {
        if (!WebhookRules.IsDestination(packet.Url)) return new(null, "DestinationBlocked");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var handler = CreateHandler();
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Post, packet.Url)
        {
            Content = new StringContent(packet.Payload, Encoding.UTF8, "application/json"),
            Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.ConnectionClose = true;
        request.Headers.Add("X-OpenNexus-Event-Id", packet.EventId.ToString());
        request.Headers.Add("X-OpenNexus-Delivery-Id", packet.DeliveryId.ToString());
        request.Headers.Add("Idempotency-Key", packet.DeliveryId.ToString());
        request.Headers.Add("X-OpenNexus-Timestamp", packet.Timestamp);
        request.Headers.Add("X-OpenNexus-Signature", packet.Signature);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return new((int)response.StatusCode, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(null, "Timeout"); }
        catch (HttpRequestException e) when (Blocked(e)) { return new(null, "DestinationBlocked"); }
        catch (WebhookDestinationBlockedException) { return new(null, "DestinationBlocked"); }
        catch (HttpRequestException) { return new(null, "TransportError"); }
    }
    private static bool Blocked(Exception e) => e is WebhookDestinationBlockedException || e.InnerException is { } inner && Blocked(inner);
}
