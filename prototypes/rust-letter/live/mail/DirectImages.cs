using System.Net;
using System.Net.Sockets;

namespace Letter;

// Used only after a per-view or per-sender opt-in. This client never receives
// the mailbox token, browser cookies, or any other account state.
internal sealed class DirectImages(Func<HttpMessageHandler>? handler = null) : IImageSource
{
    public bool Available => true;

    internal static bool Public(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetwork) return ExpressVpn.Public(address);
        if (address.AddressFamily != AddressFamily.InterNetworkV6 || address.ScopeId != 0) return false;
        // Global unicast only. Exclude transition and documentation prefixes.
        var b = address.GetAddressBytes();
        return (b[0] & 0xe0) == 0x20 &&
            !(b[0] == 0x20 && (b[1] == 2 || (b[1] == 1 && (b[2] <= 1 || (b[2] == 0xd && b[3] == 0xb8))))) &&
            !(b[0] == 0x3f && b[1] == 0xff && b[2] < 16);
    }

    static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint;
        if (host.Port != 443) throw new HttpRequestException("Invalid image destination.");
        var addresses = await Dns.GetHostAddressesAsync(host.Host.TrimEnd('.') + ".", ct);
        foreach (var address in addresses.Where(Public))
        {
            ct.ThrowIfCancellationRequested();
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                // Pin the checked result. TLS still uses the original host name.
                await socket.ConnectAsync(new IPEndPoint(address, host.Port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("No public image server is available.");
    }

    internal static SocketsHttpHandler Transport() => new()
    {
        UseCookies = false, UseProxy = false, AllowAutoRedirect = false,
        ConnectCallback = Connect, ActivityHeadersPropagator = null,
        ConnectTimeout = TimeSpan.FromSeconds(5), MaxResponseHeadersLength = 32
    };

    public async Task<PictureBatch> Retrieve(string[] urls, CancellationToken ct, Action<Dictionary<string, string>>? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        if (urls.Length == 0) return new([], "none");
        if (urls.Length > 20 || urls.Any(u => !MailPictures.Allowed(u))) return new([], "invalid");
        using var http = new HttpClient(handler?.Invoke() ?? Transport());
        http.DefaultRequestHeaders.Accept.ParseAdd("image/jpeg, image/png, image/gif, image/webp");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var tick = System.Diagnostics.Stopwatch.StartNew();
        await MailPictures.Fetch(http, urls, ct, (url, data) =>
        {
            lock (result)
            {
                ct.ThrowIfCancellationRequested();
                result[url] = data;
                if (progress != null && result.Count < urls.Length && (result.Count == 1 || tick.ElapsedMilliseconds >= 350))
                {
                    progress(new(result));
                    tick.Restart();
                }
            }
        });
        ct.ThrowIfCancellationRequested();
        return new(result, result.Count == urls.Length ? "ok" : "partial");
    }
}
