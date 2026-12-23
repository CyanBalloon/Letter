using System.Net;
using System.Net.Sockets;

namespace Letter;

// Optional, per-open-message pictures. Never share a Graph HttpClient, cookies,
// browser session, credentials, referrer, local network or disk cache here.
internal static class MailPictures
{
    private const int Limit = 2 * 1024 * 1024;
    private const int Total = 8 * 1024 * 1024;

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // Global unicast only, excluding transition and documentation prefixes.
            return (b[0] & 0xe0) == 0x20 && !(b[0]==0x20 && (b[1]==2 ||
                (b[1]==1 && (b[2] <= 1 || (b[2]==0xd && b[3]==0xb8))))) &&
                !(b[0]==0x3f && b[1]==0xff && b[2]<16);
        }
        return b[0] is not (0 or 10 or 127 or >=224) &&
            !(b[0]==100 && b[1] is >=64 and <=127) &&
            !(b[0]==169 && b[1]==254) && !(b[0]==172 && b[1] is >=16 and <=31) &&
            !(b[0]==192 && b[1] is 0 or 88 or 168) &&
            !(b[0]==198 && (b[1] is 18 or 19 || (b[1]==51 && b[2]==100))) &&
            !(b[0]==203 && b[1]==0 && b[2]==113);
    }

    internal static bool Allowed(string url) =>
        url is {Length: > 0 and <= 8192} && !url.Any(char.IsControl) &&
        Uri.TryCreate(url,UriKind.Absolute,out var u) && u.Scheme == Uri.UriSchemeHttps &&
        u.Port==443 && u.HostNameType==UriHostNameType.Dns && !u.IsLoopback && !u.IsUnc &&
        u.UserInfo.Length==0 && u.IdnHost.Contains('.') && !u.IdnHost.EndsWith(".local",StringComparison.OrdinalIgnoreCase);

    private static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context,CancellationToken ct)
    {
        var host=context.DnsEndPoint;
        var addresses=await Dns.GetHostAddressesAsync(host.Host,ct);
        foreach(var address in addresses.Where(IsPublic))
        {
            var socket = new Socket(address.AddressFamily,SocketType.Stream,ProtocolType.Tcp);
            try
            {
                // Connect to the vetted address itself, avoiding a second lookup.
                await socket.ConnectAsync(address,host.Port,ct);
                return new NetworkStream(socket,ownsSocket:true);
            }
            catch(SocketException){socket.Dispose();}
            catch {socket.Dispose(); throw;}
        }
        throw new HttpRequestException("No public image server is available.");
    }

    internal static HttpClient NewClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect=false, UseCookies=false, UseProxy=false, ConnectCallback=Connect,
        ConnectTimeout=TimeSpan.FromSeconds(4), MaxResponseHeadersLength=32
    });

    private static string? Type(ReadOnlySpan<byte> data)
    {
        if(data.Length>=8 && data[0]==0x89 && data[1..].StartsWith("PNG\r\n\u001a\n"u8))return "png";
        if(data.Length>=3 && data[0]==0xff && data[1]==0xd8 && data[2]==0xff)return "jpeg";
        if(data.StartsWith("GIF87a"u8)||data.StartsWith("GIF89a"u8))return "gif";
        if(data.StartsWith("RIFF"u8) && data.Length>=12 && data[8..].StartsWith("WEBP"u8))return "webp";
        return null;
    }

    internal static async Task<Dictionary<string,string>> Fetch(HttpClient http,string[] urls,CancellationToken ct)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(TimeSpan.FromSeconds(15));
        var pictures = new Dictionary<string,string>(StringComparer.Ordinal);
        int remaining=Total;
        await Parallel.ForEachAsync(urls.Where(Allowed).Distinct().Take(20),
            new ParallelOptions { MaxDegreeOfParallelism=4, CancellationToken=ct }, async (url,_) =>
        {
            if (time.IsCancellationRequested || Volatile.Read(ref remaining)<=0) return;
            try
            {
                using var response=await http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,time.Token);
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is > Limit or 0) return;
                await response.Content.LoadIntoBufferAsync(Limit,time.Token);
                var data=await response.Content.ReadAsByteArrayAsync(time.Token);
                if(data.Length>Limit || Type(data) is not { } mime)return;
                lock(pictures)
                {
                    if (data.Length > remaining) return;
                    remaining-=data.Length;
                    pictures[url]=$"data:image/{mime};base64,{Convert.ToBase64String(data)}";
                }
            }
            catch(Exception e) when (!ct.IsCancellationRequested && e is IOException or HttpRequestException or OperationCanceledException)
            {
                // An unavailable image leaves its alternate text in the message.
            }
        });
        return pictures;
    }
}
