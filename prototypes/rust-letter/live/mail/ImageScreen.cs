using System.Text.RegularExpressions;

namespace Letter;

// Screen requests before either image transport sees them. A delivery-specific URL
// can still disclose an open even if a VPN hides the reader's address.
internal sealed class ImageScreen
{
    readonly HashSet<string> blocked = new(StringComparer.Ordinal);
    internal int Count => blocked.Count;

    // Restrict matches to beacon endpoints, not arbitrary words in a product
    // name, host, or query string. Decode the path only for comparison.
    static readonly Regex Beacon = new(
        @"(?:^|/)(?:(?:track(?:ing)?|wf|email|mail)/opens?|open[-_]?track(?:ing)?|track[-_]?open|(?:track(?:ing)?|open|email|mail)[-_]?pixel|beacon|pixel)(?:[./;]|$)|" +
        @"(?:^|/)(?:open|opens|track|1x1|spacer|transparent)\.(?:gif|png|aspx?|php)(?:[;/]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // Some older newsletters use an HTTP or protocol-relative path for
    // static artwork. Only the HTTPS equivalent can enter the fetch list.
    // Keep the same host, reject alternate ports and never fall back to HTTP.
    internal static string? Source(string? raw)
    {
        string? url = raw?.Trim();
        if (url == null) return null;
        if (url.StartsWith("//", StringComparison.Ordinal)) return "https:" + url;
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return url;
        if (url.Length > 4096 || url.Contains('\\') || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.HostNameType != UriHostNameType.Dns || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" ||
            !uri.IsDefaultPort || Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is not (".png" or ".gif" or ".jpg" or ".jpeg" or ".webp"))
            return null;
        return "https://" + url[7..];
    }

    internal bool Reject(string? raw, bool tiny)
    {
        string? url = raw?.Trim();
        if (string.IsNullOrEmpty(url) || !MailSafety.Allowed(url)) return tiny;
        var uri = new Uri(url);
        string path = uri.GetComponents(UriComponents.Path, UriFormat.Unescaped);
        bool open = uri.Query.Length > 1 && path.TrimEnd('/').Equals("open", StringComparison.OrdinalIgnoreCase);
        if (!tiny && !open && !Beacon.IsMatch(path) &&
            !uri.IdnHost.TrimEnd('.').EndsWith(".awstrack.me", StringComparison.OrdinalIgnoreCase))
            return false;
        blocked.Add(uri.GetLeftPart(UriPartial.Query));
        return true;
    }

    // A second, larger instance of the same pixel must not cause a request.
    internal bool Allows(string url) => blocked.Count == 0 || !blocked.Contains(new Uri(url).GetLeftPart(UriPartial.Query));
}
