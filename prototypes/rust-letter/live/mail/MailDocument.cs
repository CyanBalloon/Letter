using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Letter;

internal sealed class MailDocument
{
    static readonly JsonSerializerOptions Json = new(Wire.Json)
    {
        MaxDepth = 192,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    static readonly HashSet<string> Tags = new(("body div p span a blockquote hr br pre code strong em b i s u sub sup small center font " +
        "address h1 h2 h3 h4 h5 h6 ul ol li dl dt dd img figure figcaption table caption thead tbody tfoot tr td th").Split(' '));
    static readonly HashSet<string> Drop = new(("script style object embed svg math iframe frame frameset head link base meta noscript " +
        "template title video audio source canvas button textarea select input option form").Split(' '));
    static readonly string[] Attrs = ["align", "valign", "width", "height", "dir", "lang", "colspan"];
    static readonly Regex PlainAttr = new(@"^[\w.% -]{1,32}$", RegexOptions.NonBacktracking);
    static readonly Regex SafeLink = new(@"(?:https?://|mailto:)[^\s<>""']+", RegexOptions.NonBacktracking | RegexOptions.IgnoreCase);
    static readonly Regex Breaks = new(@"\r\n?|\n", RegexOptions.NonBacktracking);
    internal static string Clean(string text, int limit = 512)
    {
        var output = new StringBuilder();
        foreach (char ch in text)
        {
            if (output.Length >= limit) break;
            if (ch is '\r' or '\n' or '\t') { output.Append(' '); continue; }
            if (char.IsControl(ch) || ch is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069') continue;
            output.Append(ch);
        }
        if (output.Length != 0 && char.IsHighSurrogate(output[^1])) output.Length--;
        return output.ToString();
    }
    readonly LetterBody body;
    readonly bool dark, original, showQuotes, serif;
    readonly int readerSize;
    internal bool HasQuotes { get; private set; }
    internal string Text { get; private set; } = "";
    static readonly Regex QuoteMarker = new(@"\n(?:_{8,}\n(?:From|De|Von):|On [^\n]{1,300} wrote:\n|-----Original Message-----)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    readonly int width;
    readonly Dictionary<string, int> remote = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> inline = new(StringComparer.Ordinal);
    readonly List<string?> images = new();
    readonly List<string> links = new();
    int bytes = 6 * 1024 * 1024, nodes = 0, chars = 0, styles = 0;
    Presentation? css;
    object? root;
    internal string[] Remote => remote.Keys.ToArray();
    internal string[] Links => links.ToArray();
    internal bool Truncated { get; private set; }
    internal int Count => images.Count(img => img != null);
    internal MailDocument(LetterBody body, bool dark, int width, string display = "formatted", int size = 18, bool serif = false, bool quotes = false)
    {
        this.body = body;
        original = display == "original"; showQuotes = quotes;
        this.dark = dark && !original; this.width = width;
        this.serif = serif; readerSize = Math.Clamp(size, 16, 29);
        if (!string.IsNullOrEmpty(body.Html) && body.Html.Length <= 2_000_000)
        {
            try
            {
                // Standalone parser only. No browser, scripting engine,
                // browsing context with a network loader, or CSS fetcher.
                using var doc = new HtmlParser(new HtmlParserOptions { IsScripting = false }).ParseDocument(body.Html);
                css = new Presentation(doc, width, this.dark);
                if (doc.Body != null)
                {
                    Text = Readable(doc.Body);
                    if (display == "simple") root = Plain(Text);
                    else
                    {
                        // Give layout its own CSS budget. Plain-text extraction is independently bounded.
                        css = new Presentation(doc, width, this.dark);
                        root = Walk(doc.Body, Tone.Paper(this.dark), Tone.Ink(this.dark), 0);
                    }
                }
                if ((root == null || chars == 0 && images.Count == 0) && doc.Body != null)
                    root = Plain("No displayable content in this email.");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                remote.Clear(); inline.Clear(); images.Clear(); links.Clear();
                root = Plain(body.Item.Preview + "\n\nThe HTML in this message could not be displayed.");
                Truncated = true;
            }
        }
        else if (!string.IsNullOrEmpty(body.Html))
        {
            root = Plain(body.Item.Preview + "\n\nThis message exceeds the safe reading size.");
            Truncated = true;
        }
        else root = Plain(body.Text);
        css = null;
    }
    int Link(string? url)
    {
        if (url == null || links.Count >= 384 || url.Length > 4096 || url.Any(char.IsControl)) return -1;
        bool mailto = url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);
        if (!mailto && !MailPictures.Allowed(url) &&
            !(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && MailPictures.Allowed("https://" + url[7..]))) return -1;
        links.Add(url); return links.Count - 1;
    }
    string Readable(IElement root)
    {
        var output = new StringBuilder();
        int visited = 0;
        void NewLine()
        {
            if (output.Length > 0 && output[^1] != '\n') output.Append('\n');
        }
        void Extract(INode node, int depth)
        {
            if (++visited > 8000 || depth > 60 || output.Length > 200000) return;
            if (node is IText t) { var line = Clean(t.Data, 40000); if (!string.IsNullOrWhiteSpace(line)) output.Append(line); else if (output.Length > 0 && output[^1] != '\n') output.Append(' '); return; }
            if (node is not IElement e || Drop.Contains(e.LocalName) || e.HasAttribute("hidden") || e.NamespaceUri != "http://www.w3.org/1999/xhtml") return;
            if (Presentation.Hidden(css!.Style(e))) return;
            bool block = e.LocalName is "div" or "p" or "li" or "br" or "tr" or "h1" or "h2" or "h3" or "blockquote" or "hr";
            if (block) NewLine();
            if (e.LocalName == "li") output.Append("• ");
            if (e.LocalName == "img") output.Append(Clean(e.GetAttribute("alt") ?? "", 150));
            foreach (var c in e.ChildNodes) { if (visited > 8000 || output.Length > 200000) break; Extract(c, depth + 1); }
            if (e.LocalName == "a" && e.GetAttribute("href") is { } href && href.Length < 4096 && MailPictures.Allowed(href)) output.Append(" <").Append(href).Append('>');
            if (e.LocalName == "td") output.Append(' ');
            if (block) NewLine();
        }
        Extract(root, 0);
        return output.ToString().Trim();
    }
    static object Break() => new { t = "br" };
    object Plain(string raw)
    {
        if (raw.Length > 200000) { raw = raw[..200000]; Truncated = true; }
        raw = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        Text = raw;
        var quotation = QuoteMarker.Match(raw);
        HasQuotes = quotation.Success;
        if (HasQuotes && !showQuotes) raw = raw[..quotation.Index].TrimEnd();
        var paragraphs = Breaks.Split(raw);
        var list = new List<object>();
        foreach (string line in paragraphs.Take(3000))
        {
            if (list.Count > 0) list.Add(Break());
            string text = Clean(line, 30000);
            int start = 0;
            foreach (Match match in SafeLink.Matches(text))
            {
                if (match.Index < start) continue;
                bool annotated = match.Index > start && text[match.Index - 1] == '<' && match.Index + match.Length < text.Length && text[match.Index + match.Length] == '>';
                string url = annotated ? match.Value : match.Value.TrimEnd('.', ',', ')', ';', ':', '!', '?');
                int link = Link(url);
                if (link < 0) continue;
                string before = text[start..(match.Index - (annotated ? 1 : 0))];
                string caption = url;
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                {
                    bool mailto = uri.Scheme == "mailto";
                    if (mailto) caption = url[7..].Split('?')[0];
                    else if (url.Length > 90) caption = uri.IdnHost + "…";
                    if (annotated && before.Length > 0 && !char.IsWhiteSpace(before[^1]))
                    {
                        int at = mailto ? before.LastIndexOfAny([' ', '\t', '<', '>']) : before.LastIndexOfAny(['!', '?', '<', '>']);
                        int sentence = before.LastIndexOf(". ", StringComparison.Ordinal);
                        if (!mailto && sentence >= 0) at = Math.Max(at, sentence);
                        string label = before[(at + 1)..].TrimStart();
                        if (label.Length is > 0 and <= 76 && (!mailto || label.Equals(caption, StringComparison.OrdinalIgnoreCase)))
                        {
                            caption = label; before = before[..^label.Length];
                        }
                    }
                }
                if (before.Length > 0) list.Add(before);
                list.Add(new { t = "a", link, s = new Dictionary<string, string> { { "color", dark ? "#acd8be" : "#276248" }, { "text-decoration-line", "underline" } }, c = new[] { caption } });
                start = match.Index + url.Length + (annotated ? 1 : 0);
                if (links.Count >= 384) break;
            }
            if (start < text.Length) list.Add(text[start..]);
        }
        if (paragraphs.Length > 3000) Truncated = true;
        return new { t = "body", s = new Dictionary<string, string> { { "color", Tone.Ink(dark).ToString() }, { "font-size", readerSize + "px" }, { "font-family", serif ? "Letter Serif" : "Letter Sans" }, { "line-height", (int)Math.Ceiling(readerSize * 1.52) + "px" } }, c = list };
    }
    int Allocate(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return -1;
        source = source.Trim();
        if (source.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
        {
            var cid = source[4..].Trim('<', '>').ToLowerInvariant();
            if (!body.InlineImages.TryGetValue(cid, out source)) return -1;
        }
        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            if (inline.TryGetValue(source, out int prior)) return prior;
            if (inline.Count >= 16 || !Images.Accept(source, out var length) || length > bytes) return -1;
            bytes -= length;
            int i = images.Count; inline.Add(source, i); images.Add(source[(source.IndexOf(',') + 1)..]); return i;
        }
        if (!MailPictures.Allowed(source)) return -1;
        if (remote.TryGetValue(source, out int known)) return known;
        if (remote.Count >= 20) return -1;
        int slot = images.Count; remote.Add(source, slot); images.Add(null); return slot;
    }
    object? Walk(INode node, Tone parent, Tone foreground, int depth, bool pre = false)
    {
        if (++nodes > 6000 || depth > 60 || chars >= 240000 || styles > 900000) { Truncated = true; return null; }
        if (node is IText text)
        {
            string data = Clean(text.Data, Math.Min(40000, 240000 - chars));
            chars += data.Length;
            if (!pre || !text.Data.Contains('\n')) return data;
            var seq = new List<object>();
            foreach (var line in Breaks.Split(text.Data[..Math.Min(40000, text.Data.Length)]).Take(1500))
            {
                if (seq.Count > 0) seq.Add(Break()); seq.Add(Clean(line, 8000));
            }
            return new { t = "span", c = seq };
        }
        if (node is not IElement el || el.NamespaceUri != "http://www.w3.org/1999/xhtml" || el.HasAttribute("hidden")) return null;
        var t = el.LocalName;
        if (Drop.Contains(t)) return null;
        if (!Tags.Contains(t)) t = "div";
        var s = css!.Style(el);
        if (Presentation.Hidden(s)) return null;
        var a = new Dictionary<string, string>();
        foreach (string name in Attrs) if (el.GetAttribute(name) is string v && PlainAttr.IsMatch(v)) a[name] = v;
        styles += s.Sum(p => p.Value.Length + p.Key.Length);
        if (t == "body")
        {
            s["width"] = "auto"; s["height"] = "auto";
            s.TryAdd("font-size", "16px"); s.TryAdd("line-height", "1.48");
            s.TryAdd("font-family", "Segoe UI, Arial, sans-serif");
        }
        var bg = Tone.Over(s.GetValueOrDefault("background-color") ?? el.GetAttribute("bgcolor"), parent);
        if (!original) bg = bg?.Panel(dark);
        if (bg != null) s["background-color"] = bg.Value.ToString(); else s.Remove("background-color");
        Tone paper = bg ?? parent;
        var declared = Tone.Over(s.GetValueOrDefault("color") ?? el.GetAttribute("color"), paper);
        int? link = null;
        if (t == "a")
        {
            int index = Link(el.GetAttribute("href"));
            if (index >= 0)
            {
                link = index;
                s.TryAdd("text-decoration-line", "underline");
                if (declared == null && s["text-decoration-line"] == "underline") declared = dark ? new Tone(169, 211, 183) : new Tone(31, 97, 70);
            }
        }
        Tone ink = original ? declared ?? foreground : (declared ?? foreground).Legible(paper, dark);
        s["color"] = ink.ToString();
        foreach (var side in new[] { "top", "bottom", "left", "right" })
        {
            var key = "border-" + side + "-color";
            if (s.TryGetValue(key, out string? paint) && Tone.From(paint) is Tone line)
                s[key] = dark && line.Contrast(paper) > 8 ? "#4b534e" : line.ToString();
        }
        if (t == "img")
        {
            foreach (string dimension in new[] { "width", "height", "max-width", "max-height" })
                if (Presentation.Tiny(s.GetValueOrDefault(dimension)) || Presentation.Tiny(el.GetAttribute(dimension))) return null;
            int slot = Allocate(el.GetAttribute("src"));
            if (slot < 0) return Clean(el.GetAttribute("alt") ?? "", 200);
            return new { t, a, s, @ref = slot, alt = Clean(el.GetAttribute("alt") ?? "", 200) };
        }
        var children = new List<object>();
        if (t == "li") children.Add(el.ParentElement?.LocalName == "ol" ? (el.ParentElement.Children.TakeWhile(child => child != el).Count() + 1) + ".  " : "•  ");
        foreach (var child in node.ChildNodes)
        {
            if (Truncated) break;
            var v = Walk(child, paper, ink, depth + 1, pre || t == "pre");
            if (v != null) children.Add(v);
        }
        return new { t, a, s, c = children, link };
    }
    internal void Add(Dictionary<string, string> pictures)
    {
        foreach (var (url, slot) in remote) images[slot] = pictures.TryGetValue(url, out var data) && Images.Accept(data, out _) ? data[(data.IndexOf(',') + 1)..] : null;
    }
    internal string Scene()
    {
        string json = JsonSerializer.Serialize(new { root, images }, Json);
        if (json.Length > 26000000) throw new LetterException("This message is too large for the reader.");
        return json;
    }
}
