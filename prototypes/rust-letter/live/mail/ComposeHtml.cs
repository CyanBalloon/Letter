using System.Net;
using System.Net.Mail;
using System.Text;

namespace Letter;

// Offsets use UTF-16, just like QString, QTextCursor and .NET strings. Older
// drafts have no formatting. Text remains the source for previews and search.
internal sealed record ComposeRun(int Start, int Length, int Style = 0, string? Link = null);
internal sealed record ComposeList(int Start, string Kind);
internal sealed record ComposeFormat(ComposeRun[]? Runs = null, ComposeList[]? Lists = null);

internal static class ComposeHtml
{
    const int Bold = 1, Italic = 2, Underline = 4, Strike = 8;
    const int MaxMarkup = 3_000_000;
    static LetterException Invalid() => new("Check message formatting or clear formatting and try again.");

    static bool ValidLink(string value)
    {
        if (value.Length > 2048 || value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) ||
            c is '<' or '>' or '"' or '\\' || MailSafety.Disguised(c))) return false;
        if (value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            return MailAddress.TryCreate(value[7..], out var address) && address.Address == value[7..] &&
                address.Address.Contains('@') && !value.Contains('?');
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            uri.Host.Length > 0 && uri.UserInfo.Length == 0;
    }

    static bool Break(char c) => c is '\r' or '\n' or '\u2028' or '\u2029';
    static bool Boundary(string text, int at) => at == 0 || at == text.Length ||
        !(char.IsHighSurrogate(text[at - 1]) && char.IsLowSurrogate(text[at]));

    static void Validate(string text, ComposeRun[] runs, ComposeList[] lists)
    {
        if (runs.Length > 20000 || lists.Length > 20000) throw Invalid();
        int next = 0;
        foreach (var r in runs)
        {
            if (r == null || r.Start < next || r.Length <= 0 || r.Length > text.Length - r.Start ||
                !Boundary(text,r.Start) || !Boundary(text,r.Start+r.Length) || (r.Style & ~15) != 0 ||
                r.Link is { Length: >0 } && !ValidLink(r.Link)) throw Invalid();
            next = r.Start+r.Length;
        }
        next = 0;
        foreach (var list in lists)
        {
            if (list == null || list.Start < next || list.Start > text.Length ||
                list.Kind is not ("ul" or "ol") || list.Start > 0 && !Break(text[list.Start-1]) ||
                list.Start is > 0 && list.Start < text.Length && text[list.Start-1]=='\r' && text[list.Start]=='\n')
                throw Invalid();
            next = list.Start+1;
        }
    }

    // Only these tags and validated link destinations can enter the message.
    // Do not rely on white-space CSS: several Outlook readers discard it.
    static void Span(StringBuilder html, string text, int from, int to, ComposeRun? run)
    {
        int style = run?.Style ?? 0;
        bool linked = !string.IsNullOrEmpty(run?.Link);
        if (linked) html.Append("<a href=\"").Append(WebUtility.HtmlEncode(run!.Link)).Append("\">");
        if ((style & Bold) != 0) html.Append("<strong>");
        if ((style & Italic) != 0) html.Append("<em>");
        if ((style & Underline) != 0) html.Append("<u>");
        if ((style & Strike) != 0) html.Append("<s>");
        for (int i = from; i < to; i++)
        {
            switch (text[i])
            {
                case '&': html.Append("&amp;"); break;
                case '<': html.Append("&lt;"); break;
                case '>': html.Append("&gt;"); break;
                case '"': html.Append("&quot;"); break;
                case '\t': html.Append("&nbsp;&nbsp;&nbsp;&nbsp;"); break;
                case ' ' when i == 0 || Break(text[i-1]) || text[i-1]==' ' ||
                              i+1 == text.Length || Break(text[i+1]):
                    html.Append("&nbsp;"); break;
                default:
                    if (!char.IsControl(text[i])) html.Append(text[i]);
                    break;
            }
        }
        if ((style & Strike) != 0) html.Append("</s>");
        if ((style & Underline) != 0) html.Append("</u>");
        if ((style & Italic) != 0) html.Append("</em>");
        if ((style & Bold) != 0) html.Append("</strong>");
        if (linked) html.Append("</a>");
    }

    internal static string Build(string text, ComposeFormat? formatting, string signature)
    {
        var runs = formatting?.Runs ?? [];
        var lists = formatting?.Lists ?? [];
        Validate(text, runs, lists);
        var html = new StringBuilder("<div style=\"font-family:Calibri,Arial,sans-serif;font-size:11pt\">");
        int span = 0, item = 0, start = 0;
        string list = "";
        bool emptyLine = false;
        while (true)
        {
            int end = start;
            while (end < text.Length && !Break(text[end])) end++;
            string kind = item < lists.Length && lists[item].Start == start ? lists[item++].Kind : "";
            if (kind != list)
            {
                if (list != "") html.Append("</").Append(list).Append('>');
                // A block list ends the preceding line by itself. Preserve a
                // deliberately empty line before it with its own break.
                else if (emptyLine) html.Append("<br>");
                if (kind != "") html.Append('<').Append(kind).Append(" style=\"margin-top:0;margin-bottom:0\">");
                list = kind;
            }
            else if (start > 0 && kind == "") html.Append("<br>");

            emptyLine = kind == "" && start == end;
            if (kind != "") html.Append("<li>");
            for (int pos = start; pos < end;)
            {
                while (span < runs.Length && runs[span].Start + runs[span].Length <= pos) span++;
                ComposeRun? run = span < runs.Length ? runs[span] : null;
                int stop = run == null ? end : Math.Min(end, run.Start > pos ? run.Start : run.Start + run.Length);
                Span(html, text, pos, stop, run?.Start <= pos ? run : null);
                pos = stop;
            }
            if (kind != "") html.Append(start == end ? "<br></li>" : "</li>");
            if (html.Length > MaxMarkup) throw new LetterException("Reduce the amount of formatting before sending.");
            if (end == text.Length) break;
            start = end + (text[end] == '\r' && end+1 < text.Length && text[end+1] == '\n' ? 2 : 1);
        }
        if (list != "") html.Append("</").Append(list).Append('>');
        if (!string.IsNullOrEmpty(signature))
        {
            // Separate the signature from the body, outside any link or list.
            if (text.Length > 0)
            {
                int breaks = list == "" ? 0 : 1;
                for (int i=text.Length-1; i>=0 && Break(text[i]) && breaks<2; --i)
                {
                    if (text[i]=='\n' && i>0 && text[i-1]=='\r') --i;
                    breaks++;
                }
                for (; breaks<2; ++breaks) html.Append("<br>");
            }
            int line = 0;
            foreach (string part in signature.ReplaceLineEndings("\n").Split('\n'))
            {
                if (line++>0) html.Append("<br>");
                Span(html,part,0,part.Length,null);
            }
        }
        return html.Append("</div>").ToString();
    }
}
