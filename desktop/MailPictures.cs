using System.Net;

namespace Letter;

// Per-open-message pictures. Never share a Graph HttpClient, cookies,
// browser session, credentials, referrer, local network or disk cache here.
internal static class MailPictures
{
    private const int Limit = 2 * 1024 * 1024;
    private const int Total = 8 * 1024 * 1024;

    internal static bool Allowed(string url)
    {
        if (url is not {Length: > 0 and <= 8192} || url.Any(char.IsControl) ||
            !Uri.TryCreate(url,UriKind.Absolute,out var u) || u.Scheme != Uri.UriSchemeHttps ||
            u.Port != 443 || u.HostNameType != UriHostNameType.Dns || u.IsLoopback || u.IsUnc ||
            u.UserInfo.Length != 0) return false;
        string host = u.IdnHost.TrimEnd('.');
        return host.Contains('.') && !IPAddress.TryParse(host,out _) &&
            !new[]{".local",".localhost",".onion",".exit",".internal",".home.arpa"}
                .Any(suffix => host.EndsWith(suffix,StringComparison.OrdinalIgnoreCase));
    }

    private static string? Type(ReadOnlySpan<byte> data)
    {
        if(data.Length>=8 && data[0]==0x89 && data[1..].StartsWith("PNG\r\n\u001a\n"u8))return "png";
        if(data.Length>=3 && data[0]==0xff && data[1]==0xd8 && data[2]==0xff)return "jpeg";
        if(data.StartsWith("GIF87a"u8)||data.StartsWith("GIF89a"u8))return "gif";
        if(data.StartsWith("RIFF"u8) && data.Length>=12 && data[8..].StartsWith("WEBP"u8))return "webp";
        return null;
    }

    internal static async Task<Dictionary<string,string>> Fetch(HttpClient http,string[] urls,CancellationToken ct,
        Action<string,string>? received = null)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(TimeSpan.FromSeconds(35));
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
                }
                string value=$"data:image/{mime};base64,{Convert.ToBase64String(data)}";
                if (received != null) received(url,value);
                else lock(pictures) pictures[url]=value;
            }
            catch(Exception e) when (!ct.IsCancellationRequested && e is IOException or HttpRequestException or OperationCanceledException)
            {
                // An unavailable image leaves its alternate text in the message.
            }
        });
        return pictures;
    }
}
