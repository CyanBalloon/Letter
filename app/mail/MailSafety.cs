using System.Globalization;
using System.Text.RegularExpressions;

namespace Letter;

internal sealed record LinkHint(string Destination, string Warning)
{
    internal bool Wrapped { get; init; }
}
internal sealed record SenderNotice(string Sender, string Reply)
{
    internal bool Flagged => Sender.Length != 0 || Reply.Length != 0;
}

// Local indicators only. A matching name or a quiet result never authenticates a sender.
internal static class MailSafety
{
    static readonly IdnMapping Idn = new() { UseStd3AsciiRules = true };
    static readonly Regex AddressInName = new(@"[\w.%+-]+@[\w-]+(?:\.[\w-]+)+", RegexOptions.NonBacktracking);
    static readonly string[] Familiar = ["microsoft.com", "outlook.com", "hotmail.com", "office.com",
        "paypal.com", "google.com", "gmail.com", "apple.com", "amazon.com", "dropbox.com", "linkedin.com"];

    internal static bool Disguised(char ch) => ch is '\u061c' or '\u200b' or '\u200e' or '\u200f'
        or >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069' or '\ufeff';

    internal static string Domain(string address)
    {
        string valid = MailEngine.ImageAddress(address);
        if (valid == "") return "";
        try { return Idn.GetAscii(valid[(valid.LastIndexOf('@') + 1)..]).ToLowerInvariant(); }
        catch (ArgumentException) { return ""; }
    }

    static bool Within(string host, string parent) =>
        host == parent || host.EndsWith("." + parent, StringComparison.Ordinal);

    static bool Related(string left, string right) => left != "" && right != "" &&
        (Within(left, right) || Within(right, left));

    static string CompareForm(string name) => name.Replace('0', 'o').Replace('1', 'l')
        .Replace('3', 'e').Replace('5', 's').Replace("rn", "m").Replace("vv", "w");

    static bool Lookalike(string host, string own)
    {
        if (host.Length == 0) return false;
        foreach (var label in host.Split('.'))
        {
            if (!label.StartsWith("xn--", StringComparison.Ordinal)) continue;
            try
            {
                var text = Idn.GetUnicode(label);
                if (text.Any(c => c is >= '\u0370' and <= '\u052f') && text.Any(char.IsAsciiLetter)) return true;
            }
            catch (ArgumentException) { return true; }
        }
        string form = CompareForm(host);
        foreach (var known in Familiar.Append(own))
        {
            if (known.Length < 5 || Within(host, known)) continue;
            if (Within(form, CompareForm(known)) || host.StartsWith(known + ".", StringComparison.Ordinal) ||
                host.Contains("." + known + ".", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    internal static SenderNotice InspectSender(LetterBody body, string own)
    {
        if (body.Item.IsDraft) return new("", "");
        var from = body.Item.From;
        string domain = Domain(from.Address);
        string warning = "";
        if (domain == "" || from.Name.Any(Disguised))
            warning = "Check the sender’s name and address";
        else if (AddressInName.Matches(from.Name).Any(m => !m.Value.Equals(from.Address, StringComparison.OrdinalIgnoreCase)))
            warning = "The sender’s name shows a different email address";
        else if (Lookalike(domain, own))
            warning = "The sender’s domain resembles another domain";
        else
        {
            string name = from.Name.Trim().ToLowerInvariant();
            if ((name is "microsoft" or "microsoft support" or "microsoft account team" or "microsoft security"
                    && !Within(domain, "microsoft.com") && !Within(domain, "microsoftonline.com")) ||
                (name is "paypal" or "paypal support" && !Within(domain, "paypal.com")) ||
                (name is "apple" or "apple support" && !Within(domain, "apple.com")) ||
                (name is "google" or "google security" && !Within(domain, "google.com")))
                warning = "Check the domain behind this sender name";
        }

        string reply = "";
        foreach (var contact in body.ReplyTo)
        {
            var other = Domain(contact.Address);
            if (other == "" || Lookalike(other, own))
                reply = "Check the reply address";
            else if (!Related(domain, other) && reply == "")
                reply = "Replies go to " + other;
        }
        return new(warning, reply);
    }

    // Uri.TryCreate can accept a name which later fails IDNA conversion.
    // Reject bad targets and treat a malformed caption as text. Neither
    // should interrupt parsing the rest of the email.
    internal static bool Allowed(string url)
    {
        try { return MailPictures.Allowed(url); }
        catch (UriFormatException) { return false; }
    }

    static string Host(Uri uri)
    {
        try { return uri.IdnHost.TrimEnd('.').ToLowerInvariant(); }
        catch (UriFormatException) { return ""; }
    }

    // Preview the destination of a Microsoft wrapper without ever rewriting the
    // URL passed to the browser. Do not follow a redirect to find a destination.
    static Uri? SafeLinksTarget(Uri uri)
    {
        if (uri.Scheme != "https" || !Within(Host(uri), "safelinks.protection.outlook.com")) return null;
        Uri? result = null;
        foreach (string field in uri.Query.TrimStart('?').Split('&'))
        {
            if (!field.StartsWith("url=", StringComparison.OrdinalIgnoreCase)) continue;
            if (result != null || !Uri.TryCreate(Uri.UnescapeDataString(field[4..]), UriKind.Absolute, out result) ||
                result.Scheme is not ("http" or "https") || result.UserInfo != "" || result.HostNameType != UriHostNameType.Dns)
                return null;
        }
        return result;
    }

    static string LabelHost(string label)
    {
        if (label is not { Length: > 2 and <= 2048 } || !label.Contains('.') || label.Any(char.IsWhiteSpace)) return "";
        var raw = label.Contains("://") ? label : "https://" + label;
        return Uri.TryCreate(raw, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            uri.UserInfo == "" && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.') ? Host(uri) : "";
    }

    internal static LinkHint InspectLink(string url, string caption, string own)
    {
        string label = caption.Trim();
        if (url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            string address = Uri.UnescapeDataString(url[7..].Split('?', '#')[0]);
            string target = MailEngine.ImageAddress(address);
            if (target == "") return new("Email link", "Check the recipient address");
            bool mismatch = AddressInName.Matches(label).Any(m => !m.Value.Equals(target, StringComparison.OrdinalIgnoreCase));
            return new(target, mismatch || label.Any(Disguised) || Lookalike(Domain(target), own)
                ? "Check the linked email address" : "");
        }
        var outer = new Uri(url);
        var inner = SafeLinksTarget(outer);
        var targetUri = inner ?? outer;
        string host = Host(targetUri);
        string shown = LabelHost(label);
        string warning = "";
        if (host == "") return new(Host(outer), "Check the link destination");
        if (label.Any(Disguised) || url.Any(Disguised)) warning = "This link contains hidden characters";
        else if (shown != "" && !Related(shown, host) && shown != Host(outer)) warning = "The link text names a different domain";
        else if (Lookalike(host, own)) warning = "This address resembles another domain";
        else if (targetUri.Scheme == "http") warning = "Unencrypted HTTP";
        return new(host + (inner == null ? "" : "  ·  via Microsoft Safe Links"), warning)
        {
            Wrapped = inner != null && warning == "" && Allowed(inner.AbsoluteUri)
        };
    }
}
