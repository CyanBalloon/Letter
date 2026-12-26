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

    internal bool Reject(string? raw, bool tiny)
    {
        string? url = raw?.Trim();
        if (string.IsNullOrEmpty(url) || !MailPictures.Allowed(url)) return tiny;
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
