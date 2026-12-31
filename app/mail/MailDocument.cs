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
    // A nested table consumes four DOM levels before any content. Some
    // ordinary receipts have 70–100 levels. Each node adds a JSON object
    // and a child array. Keep both bounds in sync with the native reader.
    const int MaxDepth = 128, MaxNodes = 10000, MaxSourceDepth = 768;
    static readonly JsonSerializerOptions Json = new(Wire.Json)
    {
        MaxDepth = 2 * MaxDepth + 16,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    static readonly HashSet<string> Tags = new(("body div p span a blockquote hr br pre code strong em b i s del strike u sub sup small center font " +
        "address h1 h2 h3 h4 h5 h6 ul ol li dl dt dd img figure figcaption table caption thead tbody tfoot tr td th").Split(' '));
    static readonly HashSet<string> Drop = new(("script style object embed svg math iframe frame frameset head link base meta noscript " +
        "template title video audio source canvas button textarea select input option form").Split(' '));
    static readonly string[] Attrs = ["align", "valign", "width", "height", "dir", "lang", "colspan", "rowspan", "cellpadding", "cellspacing"];
    static readonly Regex PlainAttr = new(@"^[\w.% -]{1,32}$", RegexOptions.NonBacktracking);
    static readonly Regex SafeLink = new(@"(?:https?://|mailto:)[^\s<>""']+", RegexOptions.NonBacktracking | RegexOptions.IgnoreCase);
    static readonly Regex Breaks = new(@"\r\n?|\n", RegexOptions.NonBacktracking);
    internal static string Clean(string text, int limit = 512, bool preserveTabs = false)
    {
        var output = new StringBuilder();
        foreach (char ch in text)
        {
            if (output.Length >= limit) break;
            if (ch is '\r' or '\n' or '\t') { output.Append(preserveTabs && ch == '\t' ? '\t' : ' '); continue; }
            if (char.IsControl(ch) || MailSafety.Disguised(ch)) continue;
            output.Append(ch);
        }
        if (output.Length != 0 && char.IsHighSurrogate(output[^1])) output.Length--;
        return output.ToString();
    }
    readonly LetterBody body;
    readonly bool dark, original, showQuotes, serif;
    readonly Tone readerPaper, readerInk, readerAccent;
    readonly int readerSize;
    internal bool HasQuotes { get; private set; }
    internal string Text { get; private set; } = "";
    static readonly Regex QuoteMarker = new(@"\n(?:_{8,}\n(?:From|De|Von):|On [^\n]{1,300} wrote:\n|-----Original Message-----)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    readonly int width;
    readonly Dictionary<string, int> remote = new(StringComparer.Ordinal);
    readonly ImageScreen screen = new();
    readonly Dictionary<string, int> inline = new(StringComparer.Ordinal);
    readonly List<string?> images = new();
    // A decorated box can reuse a picture declared by a visible <img> later
    // in the message. CSS alone never allocates a URL or triggers a download.
    sealed record PictureBox(Dictionary<string, string> A, Dictionary<string, string> S)
    {
        public int? Ref { get; set; }
        public string T => Ref.HasValue ? "img" : "div";
    }
    static readonly Regex Background = new(
        @"(?:^|;)\s*background(?:-image)?\s*:\s*url\(\s*['""]?(https://[^'""()\s]+)['""]?\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    readonly List<(string Source, PictureBox Box)> backgrounds = new();
    readonly List<string> links = new();
    readonly string own;
    internal SenderNotice Sender { get; }
    internal List<LinkHint> LinkHints { get; } = new();
    internal int LinkAlerts => LinkHints.Count(h => h.Warning != "");
    int bytes = 6 * 1024 * 1024, nodes = 0, chars = 0, styles = 0;
    bool Exhausted => nodes > MaxNodes || chars >= 240000 || styles > 900000;
    Presentation? css;
    object? root;
    internal string[] Remote => remote.Keys.Where(screen.Allows).ToArray();
    internal int BlockedTrackers => screen.Count;
    internal string[] Links => links.ToArray();
    internal bool Truncated { get; private set; }
    internal int Count => images.Count(img => img != null);
    internal MailDocument(LetterBody body, bool dark, int width, string display = "formatted", int size = 18, bool serif = false, bool quotes = false, string account = "", ReaderColors? colors = null)
    {
        this.body = body;
        own = MailSafety.Domain(account);
        Sender = MailSafety.InspectSender(body, own);
        original = display == "original"; showQuotes = quotes;
        this.dark = dark && !original; this.width = width;
        this.serif = serif; readerSize = Math.Clamp(size, 16, 29);
        // Use the exact frame surface for unstyled text and white HTML
        // backgrounds. Preserve explicit, legible sender styling.
        readerPaper = original ? new(255, 255, 255) : colors == null ? Tone.Paper(this.dark) : Tone.FromArgb(colors.Paper);
        readerInk = original ? new(0, 0, 0) : colors == null ? Tone.Ink(this.dark) : Tone.FromArgb(colors.Ink).Legible(readerPaper, this.dark);
        readerAccent = original || colors == null ? this.dark ? new(130, 178, 255) : new(0, 83, 180) : Tone.FromArgb(colors.Accent);
        if (!string.IsNullOrEmpty(body.Html) && body.Html.Length <= 2_000_000)
        {
            try
            {
                // Standalone parser only. No browser, scripting engine,
                // browsing context with a network loader, or CSS fetcher.
                using var doc = new HtmlParser(new HtmlParserOptions { IsScripting = false, MaximumDepth = MaxSourceDepth }).ParseDocument(body.Html);
                css = new Presentation(doc, width, this.dark);
                if (doc.Body != null)
                {
                    Text = Readable(doc.Body);
                    if (display == "simple" || unsafeDepth)
                    {
                        Truncated |= textClipped;
                        root = Plain(Text);
                    }
                    else
                    {
                        // Give layout its own CSS budget. Plain-text extraction is independently bounded.
                        css = new Presentation(doc, width, this.dark);
                        root = Walk(doc.Body, readerPaper, readerInk, 0);
                        foreach (var (source, box) in backgrounds)
                            if (remote.TryGetValue(source, out int slot) && screen.Allows(source))
                            {
                                box.Ref = slot;
                                box.S["object-fit"] = "cover";
                            }
                        backgrounds.Clear();
                    }
                }
                root ??= Plain("");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                remote.Clear(); inline.Clear(); images.Clear(); links.Clear(); LinkHints.Clear();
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
    static bool AllowedLink(string? url)
    {
        if (url == null || url.Length > 4096 || url.Any(char.IsControl)) return false;
        return url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || MailSafety.Allowed(url) ||
            url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && MailSafety.Allowed("https://" + url[7..]);
    }
    int Link(string url, string caption) => Link(url, MailSafety.InspectLink(url, caption, own));
    int Link(string url, LinkHint hint)
    {
        LinkHints.Add(hint);
        links.Add(url); return links.Count - 1;
    }
    bool deepThread, unsafeDepth, textClipped;
    string Readable(IElement root)
    {
        // Copied replies can contain hundreds of nested divs. Read the
        // accessible text iteratively, without putting the DOM on the stack.
        var output = new StringBuilder();
        void NewLine()
        {
            if (output.Length > 0 && output[^1] != '\n') output.Append('\n');
        }
        var pending = new Stack<(INode Node, int Index)>();
        pending.Push((root, -1));
        int visited = 0, depth = 0;
        while (pending.TryPop(out var item))
        {
            if (output.Length >= 200000 || item.Index < 0 && ++visited > MaxNodes)
            {
                textClipped = true;
                break;
            }
            if (item.Index >= 0 && item.Index < item.Node.ChildNodes.Length)
            {
                pending.Push((item.Node, item.Index + 1));
                pending.Push((item.Node.ChildNodes[item.Index], -1));
                continue;
            }
            if (item.Node is IText t)
            {
                textClipped |= t.Data.Length > 200000 - output.Length;
                var line = Clean(t.Data, 200000 - output.Length);
                if (!string.IsNullOrWhiteSpace(line)) output.Append(line);
                else if (output.Length > 0 && output[^1] != '\n') output.Append(' ');
                continue;
            }
            if (item.Node is not IElement e || Drop.Contains(e.LocalName) || e.HasAttribute("hidden") || e.NamespaceUri != "http://www.w3.org/1999/xhtml") continue;
            bool block = e.LocalName is "div" or "p" or "li" or "br" or "tr" or "h1" or "h2" or "h3" or "blockquote" or "hr";
            if (item.Index >= 0)
            {
                --depth;
                if (e.LocalName == "a" && e.GetAttribute("href") is { } href && href.Length < 4096 && MailSafety.Allowed(href)) output.Append(" <").Append(href).Append('>');
                if (e.LocalName == "td") output.Append(' ');
                if (block) NewLine();
                continue;
            }
            // At its depth cap the HTML parser reattaches children as
            // siblings. Do not trust visibility or request pictures from a
            // flattened subtree. Retain readable text outside that branch.
            if (depth >= MaxSourceDepth - 3) { Truncated = unsafeDepth = true; continue; }
            if (Presentation.Hidden(css!.Style(e))) continue;
            if (block) NewLine();
            if (e.LocalName == "li") output.Append("• ");
            if (e.LocalName == "img") output.Append(Clean(e.GetAttribute("alt") ?? "", 200));
            if (++depth > MaxDepth - 4) deepThread = true;
            pending.Push((e, 0));
        }
        return output.ToString().Trim();
    }
    // Fold redundant structural wrappers only in unusually deep threads.
    // Keep normal table layouts and all text, links and images. Check each
    // wrapper's visibility before descending, even when it draws no box.
    IEnumerable<INode?> ThreadChildren(INode parent)
    {
        var pending = new Stack<(INode Parent, int Index)>();
        pending.Push((parent, 0));
        while (pending.TryPop(out var item))
        {
            if (item.Index >= item.Parent.ChildNodes.Length) continue;
            var child = item.Parent.ChildNodes[item.Index];
            pending.Push((item.Parent, item.Index + 1));
            if (child is IElement wrapper && wrapper.LocalName is "div" or "span" or "blockquote"
                && wrapper.ChildElementCount != 0 && wrapper.NamespaceUri == "http://www.w3.org/1999/xhtml")
            {
                if (++nodes > MaxNodes) { Truncated = true; yield break; }
                if (wrapper.HasAttribute("hidden") || Presentation.Hidden(css!.Style(wrapper))) continue;
                if (wrapper.LocalName != "span") yield return null;
                pending.Push((wrapper, 0));
            }
            else yield return child;
        }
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
            if (line.Length > 30000) Truncated = true;
            string text = Clean(line, 30000);
            int start = 0;
            foreach (Match match in SafeLink.Matches(text))
            {
                if (links.Count >= 384) break;
                if (match.Index < start) continue;
                bool annotated = match.Index > start && text[match.Index - 1] == '<' && match.Index + match.Length < text.Length && text[match.Index + match.Length] == '>';
                string url = annotated ? match.Value : match.Value.TrimEnd('.', ',', ')', ';', ':', '!', '?');
                if (!AllowedLink(url)) continue;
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
                int link = Link(url, annotated ? caption : "");
                if (before.Length > 0) list.Add(before);
                list.Add(new { t = "a", link, s = new Dictionary<string, string> { { "color", readerAccent.Legible(readerPaper, dark).ToString() }, { "text-decoration-line", "underline" } }, c = new[] { caption } });
                start = match.Index + url.Length + (annotated ? 1 : 0);
            }
            if (start < text.Length) list.Add(text[start..]);
        }
        if (paragraphs.Length > 3000) Truncated = true;
        return new { t = "body", plainText = true, s = new Dictionary<string, string> { { "color", readerInk.ToString() }, { "font-size", readerSize + "px" }, { "font-family", serif ? "Letter Serif" : "Letter Sans" }, { "line-height", (int)Math.Ceiling(readerSize * 1.52) + "px" } }, c = list };
    }
    int Allocate(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return -1;
        source = source.Trim();
        if (source.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
        {
            var cid = source[4..].Trim('<', '>').ToLowerInvariant();
            if (!body.InlineImages.TryGetValue(cid, out source))
            {
                // A CID is a local attachment key. Decoding a percent-escaped
                // identifier must never turn it into an external request.
                if (!cid.Contains('%') || cid.Length > 2048 ||
                    !body.InlineImages.TryGetValue(Uri.UnescapeDataString(cid).Trim('<', '>'), out source)) return -1;
            }
            if (!source.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return -1;
        }
        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            if (inline.TryGetValue(source, out int prior)) return prior;
            if (inline.Count >= 16 || !Images.Accept(source, out var length) || length > bytes) return -1;
            bytes -= length;
            int i = images.Count; inline.Add(source, i); images.Add(source[(source.IndexOf(',') + 1)..]); return i;
        }
        if (css?.BudgetSpent == true || !MailSafety.Allowed(source)) return -1;
        if (remote.TryGetValue(source, out int known)) return known;
        if (remote.Count >= 20) return -1;
        int slot = images.Count; remote.Add(source, slot); images.Add(null); return slot;
    }
    static string Marker(string? type, int number, bool ordered)
    {
        if (type is "none" or "circle" or "square" or "disc")
            return type switch { "none" => "", "circle" => "◦", "square" => "▪", _ => "•" };
        string marker = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (type is "lower-alpha" or "lower-latin" or "upper-alpha" or "upper-latin")
        {
            if (number > 0)
            {
                marker = "";
                while (number > 0)
                {
                    --number;
                    marker = (char)('A' + number % 26) + marker;
                    number /= 26;
                }
            }
        }
        else if (type is "lower-roman" or "upper-roman")
        {
            if (number is > 0 and < 4000)
            {
                string Roman(int n, string one, string five, string ten) => n switch
                {
                    4 => one + five, 9 => one + ten,
                    _ => (n >= 5 ? five : "") + new string(one[0], n % 5)
                };
                marker = new string('M', number / 1000) + Roman(number / 100 % 10, "C", "D", "M")
                    + Roman(number / 10 % 10, "X", "L", "C") + Roman(number % 10, "I", "V", "X");
            }
        }
        else if (!ordered && type != "decimal") return "•";
        return (type?.StartsWith("lower-", StringComparison.Ordinal) == true ? marker.ToLowerInvariant() : marker) + ".";
    }
    static string? LegacyColor(IElement element, string name)
    {
        string? color = element.GetAttribute(name)?.Trim();
        return color is { Length: 3 or 6 } && color.All(char.IsAsciiHexDigit) ? "#" + color : color;
    }
    // Some converted messages contain both addr and <mailto:addr>.
    // A typed node lets us remove the adjacent copy only when the
    // address, approved destination and literal caption all agree.
    sealed record AddressLink(Dictionary<string, string> A, Dictionary<string, string> S, string[] C, int Link)
    {
        public string T => "a";
    }

    static bool DuplicateAddress(string before, string address)
    {
        int start = before.Length - address.Length - 1;
        return start >= 0 && (start == 0 || char.IsWhiteSpace(before[start - 1])) &&
            before.EndsWith('<') && before.AsSpan(start, address.Length).SequenceEqual(address);
    }

    // Outlook also emits unlinked, angle-bracketed Safe Links in some
    // HTML replies. Only shorten an entire verified wrapper. Never parse
    // these inside another link, in preformatted text or after filtering
    // hidden characters. Copying the message still uses the source text.
    void AppendAnnotated(List<object> parts, string data, Tone paper)
    {
        int start = 0;
        foreach (Match match in SafeLink.Matches(data))
        {
            if (links.Count >= 384 || nodes + 2 > MaxNodes) break;
            int left = match.Index - 1, right = match.Index + match.Length;
            if (left < start || data[left] != '<' || right >= data.Length || data[right] != '>' ||
                match.Length is <= 110 or > 4096 || !match.Value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                !MailSafety.Allowed(match.Value)) continue;
            var hint = MailSafety.InspectLink(match.Value, match.Value, own);
            if (!hint.Wrapped) continue;
            string marker = "[" + new Uri(match.Value).Host + "]";
            if (data.AsSpan(start, left - start).EndsWith(marker, StringComparison.OrdinalIgnoreCase))
                left -= marker.Length;
            if (left > start) parts.Add(data[start..left]);
            int link = Link(match.Value, hint);
            string caption = hint.Destination;
            if (left > 0 && !char.IsWhiteSpace(data[left - 1])) caption = " " + caption;
            if (right + 1 < data.Length && char.IsLetterOrDigit(data[right + 1])) caption += " ";
            parts.Add(new { t = "a", link, s = new Dictionary<string, string> {
                ["color"] = readerAccent.Legible(paper, dark).ToString(), ["text-decoration-line"] = "underline"
            }, c = new[] { caption } });
            start = right + 1;
            nodes += 2;
        }
        if (start < data.Length) parts.Add(data[start..]);
    }

    object? Walk(INode node, Tone parent, Tone foreground, int depth, bool pre = false, StringBuilder? label = null, string? marker = null)
    {
        ++nodes;
        if (Exhausted || depth > MaxDepth) { Truncated = true; return null; }
        if (node is IText text)
        {
            // Use visible text only. Hidden spans must not mask a misleading URL.
            if (label != null && label.Length < 2048)
                label.Append(text.Data.AsSpan(0, Math.Min(2048 - label.Length, text.Data.Length)));
            int limit = Math.Min(40000, 240000 - chars);
            Truncated |= text.Data.Length > limit;
            string data = Clean(text.Data, limit, pre);
            chars += data.Length;
            if (!pre || !Breaks.IsMatch(text.Data)) return data;
            var seq = new List<object>();
            var lines = Breaks.Split(text.Data[..Math.Min(limit, text.Data.Length)]);
            if (lines.Length > 1500) Truncated = true;
            foreach (var line in lines.Take(1500))
            {
                nodes += seq.Count == 0 ? 1 : 2;
                if (nodes > MaxNodes) { Truncated = true; break; }
                if (line.Length > 8000) Truncated = true;
                if (seq.Count > 0) seq.Add(Break());
                seq.Add(Clean(line, 8000, true));
            }
            return new { t = "span", c = seq };
        }
        if (node is not IElement el || el.NamespaceUri != "http://www.w3.org/1999/xhtml") return null;
        var t = el.LocalName;
        if (Drop.Contains(t) || t != "img" && el.HasAttribute("hidden")) return null;
        if (t == "wbr") return new { t };
        if (t is "abbr" or "bdi" or "bdo" or "cite" or "ins" or "kbd" or "label" or "mark" or "q" or "samp" or "time" or "var")
            t = "span";
        if (!Tags.Contains(t)) t = "div";
        var s = css!.Style(el);
        string? source = t == "img" ? ImageScreen.Source(el.GetAttribute("src")) : null;
        if (t == "img")
        {
            bool tiny = el.HasAttribute("hidden") || Presentation.Transparent(s);
            foreach (string dimension in new[] { "width", "height", "max-width", "max-height" })
                tiny |= Presentation.Tiny(s.GetValueOrDefault(dimension)) || Presentation.Tiny(el.GetAttribute(dimension));
            if (screen.Reject(source, tiny)) return null;
        }
        if (Presentation.Hidden(s))
        {
            var picture = css.OverflowImage(el, s);
            return picture == null ? null : Walk(picture, parent, foreground, depth + 1, pre, label);
        }
        var a = new Dictionary<string, string>();
        foreach (string name in Attrs)
        {
            // Legacy size attributes size tables and replaced content.
            // Mail editors also leave them on list items and paragraphs,
            // where an HTML reader ignores them. CSS dimensions still apply.
            if (name is "width" or "height" && t is not ("table" or "td" or "th" or "img" or "hr") &&
                !(t == "tr" && name == "height")) continue;
            if (el.GetAttribute(name) is string v && PlainAttr.IsMatch(v)) a[name] = v.Trim().ToLowerInvariant();
        }
        styles += s.Sum(p => p.Value.Length + p.Key.Length);
        if (t == "body")
        {
            s["width"] = "auto"; s["height"] = "auto";
            s.TryAdd("font-size", "15px"); s.TryAdd("line-height", "normal");
            s.TryAdd("font-family", "Segoe UI, Arial, sans-serif");
        }
        var bg = Tone.Over(s.GetValueOrDefault("background-color") ?? LegacyColor(el, "bgcolor"), parent);
        if (!original) bg = bg?.Panel(dark, readerPaper);
        if (bg != null) s["background-color"] = bg.Value.ToString(); else s.Remove("background-color");
        Tone paper = bg ?? parent;
        var declared = Tone.Over(s.GetValueOrDefault("color") ?? LegacyColor(el, "color"), paper);
        string? href = t == "a" && links.Count < 384 ? el.GetAttribute("href") : null;
        if (href != null && AllowedLink(href))
        {
            label = new StringBuilder();
            s.TryAdd("text-decoration-line", "underline");
            if (declared == null && s["text-decoration-line"] == "underline") declared = readerAccent;
        }
        else href = null;
        Tone ink = original ? declared ?? foreground : (declared ?? foreground).Legible(paper, dark);
        s["color"] = ink.ToString();
        foreach (var side in new[] { "top", "bottom", "left", "right" })
        {
            var key = "border-" + side + "-color";
            if (s.TryGetValue(key, out string? paint) && Tone.Over(paint, paper) is Tone line)
                s[key] = dark && line.Chroma <= 16 && line.Contrast(paper) > 8 && line != new Tone(255, 255, 255)
                    ? "#a3a6a8" : line.ToString();
        }
        if (t == "div" && el.ChildElementCount == 0 && s.ContainsKey("width") && s.ContainsKey("height") &&
            backgrounds.Count < 64 && el.GetAttribute("style") is { Length: <= 8000 } style &&
            Background.Match(style) is { Success: true } match && string.IsNullOrWhiteSpace(el.TextContent))
        {
            var box = new PictureBox(a, s);
            backgrounds.Add((match.Groups[1].Value, box));
            return box;
        }
        if (t == "img")
        {
            var alt = Clean(el.GetAttribute("alt") ?? "", 200);
            if (label != null && label.Length < 2048) label.Append(alt);
            int slot = Allocate(source);
            if (slot < 0 && alt.Length == 0) return null;
            return new { t, a, s, @ref = slot, alt };
        }
        var children = new List<object>();
        bool preserve = s.GetValueOrDefault("white-space") is "pre-wrap" or "pre" or "pre-line" or "break-spaces";
        if (t == "li" && s.GetValueOrDefault("list-style-type") != "none") a["marker"] = marker ?? "•";
        bool reversed = t == "ol" && el.HasAttribute("reversed");
        int ordinal = t == "ol" && int.TryParse(el.GetAttribute("start"), out int start) ? Math.Clamp(start, -9999, 9999)
            : reversed ? el.Children.Count(child => child.LocalName == "li") : 1;
        bool compact = deepThread && depth >= 32;
        IEnumerable<INode?> contents = compact ? ThreadChildren(node) : node.ChildNodes;
        bool needsBreak = false;
        foreach (var child in contents)
        {
            // A too-deep branch cannot consume the rest of the message.
            if (Exhausted) { Truncated = true; break; }
            if (child == null)
            {
                if (needsBreak) children.Add(Break());
                needsBreak = false;
                continue;
            }
            string? bullet = null;
            if (child is IElement { LocalName: "li" } item)
            {
                if (int.TryParse(item.GetAttribute("value"), out int value)) ordinal = Math.Clamp(value, -9999, 9999);
                bullet = Marker(s.GetValueOrDefault("list-style-type"), ordinal, t == "ol");
                ordinal += reversed ? -1 : 1;
            }
            var v = Walk(child, paper, ink, depth + 1, pre || preserve, label, bullet);
            if (v == null) continue;
            if (v is string data && child is IText literal && !pre && !preserve && label == null && t != "a" &&
                data.Length == literal.Data.Length)
            {
                if (data.StartsWith('>') && children is [.., string before, AddressLink address] &&
                    DuplicateAddress(before, address.C[0]))
                {
                    children[^2] = before[..^(address.C[0].Length + 1)];
                    data = data[1..];
                }
                if (data.Contains("safelinks.protection.outlook.com/", StringComparison.OrdinalIgnoreCase))
                    AppendAnnotated(children, data, paper);
                else children.Add(data);
            }
            else children.Add(v);
            if (compact && !(v is string str && string.IsNullOrWhiteSpace(str)))
                needsBreak = child is IText or IElement { LocalName: "span" or "a" or "b" or "strong" or "i" or "em" or "font" };
        }
        int? link = href != null && links.Count < 384 ? Link(href, label!.ToString()) : null;
        // Some mail uses the whole Microsoft tracking URL as the label.
        // Compact only an exact literal copy. Keep descriptive captions,
        // warnings, preformatted text, the original href and copied text.
        if (link is int index && href != null && !pre && !preserve && children is [string raw] && raw.Trim() == href)
        {
            var hint = LinkHints[index];
            if (href.Length > 110 && hint.Wrapped) children[0] = hint.Destination;
            else if (href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && raw == href &&
                hint.Warning == "" && hint.Destination.Equals(href[7..], StringComparison.OrdinalIgnoreCase))
                return new AddressLink(a, s, [href[7..]], index);
        }
        return new { t, a, s, c = children, link };
    }
    internal void Add(Dictionary<string, string> pictures)
    {
        foreach (var (url, slot) in remote) images[slot] = screen.Allows(url) && pictures.TryGetValue(url, out var data) && Images.Accept(data, out _) ? data[(data.IndexOf(',') + 1)..] : null;
    }
    internal string Scene()
    {
        // Shown only if the native page contains neither text nor a
        // decoded image. Keep the notice out of copy, replies and links.
        string empty = images.Count > 0 ? "This message contains images that haven’t loaded."
            : Text.Length > 0 ? "No visible content. Choose “Show simplified text” in the message menu."
            : "This message has no body text.";
        string json = JsonSerializer.Serialize(new { root, images, empty, paper = dark ? readerPaper.ToString() : null }, Json);
        if (json.Length > 26000000) throw new LetterException("This message is too large for the reader.");
        return json;
    }
}
