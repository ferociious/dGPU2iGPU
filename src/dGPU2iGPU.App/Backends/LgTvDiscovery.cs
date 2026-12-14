using System.Net;
using System.Net.Sockets;
using System.Text;

namespace dGPU2iGPU.App.Backends;

/// <summary>
/// Discovers LG webOS TVs on the local LAN using UDP SSDP multicast (<c>239.255.255.250:1900</c>).
/// </summary>
public static class LgTvDiscovery
{
    private const string MulticastAddress = "239.255.255.250";
    private const int SsdpPort = 1900;

    public static async Task<IReadOnlyList<string>> DiscoverAsync(
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(2.5);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.EnableBroadcast = true;
        udp.Client.ReceiveTimeout = (int)wait.TotalMilliseconds;

        var request =
            "M-SEARCH * HTTP/1.1\r\n" +
            $"HOST: {MulticastAddress}:{SsdpPort}\r\n" +
            "MAN: \"ssdp:discover\"\r\n" +
            "MX: 2\r\n" +
            "ST: urn:lge-com:service:webos-second-screen:1\r\n" +
            "\r\n";

        var payload = Encoding.ASCII.GetBytes(request);
        var endpoint = new IPEndPoint(IPAddress.Parse(MulticastAddress), SsdpPort);
        await udp.SendAsync(payload, payload.Length, endpoint).ConfigureAwait(false);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(wait);

        try
        {
            while (!cts.IsCancellationRequested)
            {
                var result = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                var text = Encoding.ASCII.GetString(result.Buffer);
                if (text.Contains("webos", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("lge", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("LG", StringComparison.Ordinal))
                {
                    found.Add(result.RemoteEndPoint.Address.ToString());
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Discovery window elapsed.
        }
        catch (SocketException)
        {
            // Ignore transient socket close/timeout.
        }

        return found.OrderBy(ip => ip, StringComparer.Ordinal).ToList();
    }
}
