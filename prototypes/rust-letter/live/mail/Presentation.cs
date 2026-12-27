using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Letter;

// Input is data for a small Qt layout vocabulary. No raw markup, attribute
// names, selectors, live URLs, font sources or actions pass through.
internal sealed class Presentation
{
    static readonly string[] Sides = ["top", "right", "bottom", "left"];
    static readonly HashSet<string> Props = new(("color background-color font-size font-weight font-family font-style " +
        "line-height text-align text-decoration-line display width height min-width max-width max-height object-fit vertical-align opacity visibility " +
        "letter-spacing white-space border-top-left-radius float overflow overflow-x overflow-y box-sizing").Split(' '));
    static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static readonly Regex Value = new(@"^[a-zA-Z0-9 #(),.%+'""-]{1,240}$", RegexOptions.NonBacktracking);
    static readonly Regex Edges = new(@"^(padding|margin)-(left|right|top|bottom)$|^border-(left|right|top|bottom)-(color|width|style)$", RegexOptions.NonBacktracking);
    static readonly Regex Selector = new(@"^(?:[a-zA-Z][\w-]*|\*)?(?:[.#][\w-]+)*$", RegexOptions.NonBacktracking);
    static readonly Regex Important = new(@"!\s*important\s*$", RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Font = new(@"^(?<tokens>(?:(?:normal|italic|oblique|small-caps|bold|bolder|lighter|[1-9]00)\s+)*)(?<size>[\d.]+(?:px|pt|em|rem|%))(?:\s*/\s*(?<height>[\d.]+(?:px|pt|em|rem|%)?|normal))?\s+(?<family>.+)$", RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Media = new(@"(?:max|min)-width\s*:\s*\d{1,4}px", RegexOptions.NonBacktracking);
    sealed class Declarations
    {
        internal readonly Dictionary<string, string> Standard = new(), Priority = new();
    }
    readonly List<(string[] path, Declarations css, int order)> rules = new();
    readonly int width;
    readonly bool dark;
    int cost = 0;
    public Presentation(IDocument doc, int width, bool dark = false)
    {
        this.width = Math.Clamp(width, 240, 1200);
        this.dark = dark;
        int chars = 0;
        foreach (var style in doc.QuerySelectorAll("style").Take(12))
        {
            var text = style.TextContent;
            if ((chars += text.Length) > 96000) break;
            if (style.GetAttribute("media") is string query && !MediaApplies(query)) continue;
            Rules(Regex.Replace(text, @"/\*.*?\*/", "", RegexOptions.Singleline, TimeSpan.FromMilliseconds(75)), 0);
        }
        rules = rules.OrderBy(x => x.order).ToList();
    }
    bool MediaApplies(string query)
    {
        if (query.Length > 512) return false;
        foreach (var raw in query.ToLowerInvariant().Split(','))
        {
            var part = raw.Trim();
            if (part.StartsWith("print") || part.StartsWith("not ") || part.Contains("speech")) continue;
            bool scheme = part.Contains("prefers-color-scheme");
            if (scheme && !part.Contains(dark ? "dark" : "light")) continue;
            var matches = Media.Matches(part);
            if (!scheme && matches.Count == 0 && part is not ("screen" or "all" or "only screen" or "")) continue;
            if (matches.All(m =>
            {
                if (!int.TryParse(m.Value.Split(':')[1][..^2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int limit)) return false;
                return m.Value.StartsWith("max") ? width <= limit : width >= limit;
            })) return true;
        }
        return false;
    }
    void Rules(string text, int depth)
    {
        if (depth > 2) return;
        int position = 0;
        while (position < text.Length && rules.Count < 240)
        {
            int open = text.IndexOf('{', position); if (open < 0) return;
            int level = 1, stop = open + 1;
            for (; stop < text.Length && level > 0; stop++)
            {
                if (text[stop] == '{') level++;
                if (text[stop] == '}') level--;
            }
            if (level != 0) break;
            string key = text[position..open].Trim(), block = text[(open + 1)..(stop - 1)];
            position = stop;
            if (key.Length > 512 || block.Length == 0) continue;
            if (key.StartsWith("@media", StringComparison.OrdinalIgnoreCase))
            {
                if (MediaApplies(key[6..])) Rules(block, depth + 1);
                continue;
            }
            if (key.Contains('@') || key.Contains(':')) continue;
            var style = Parse(block);
            if (style.Standard.Count == 0 && style.Priority.Count == 0) continue;
            foreach (string part in key.Split(',').Take(24))
            {
                string[] path = Spaces.Split(part.Trim());
                if (path.Length > 3 || path.Any(v => v.Length is 0 or > 70 || !Selector.IsMatch(v))) continue;
                int order = path.Sum(p => p.Count(c => c == '#') * 10000 + p.Count(c => c == '.') * 100 + (char.IsLetter(p[0]) ? 1 : 0));
                rules.Add((path, style, order));
            }
        }
    }
    static bool Matches(IElement? el, string name)
    {
        if (el == null) return false;
        int dot = name.IndexOfAny(['.', '#']);
        if (dot != 0 && name[0] != '*' && !el.LocalName.Equals(dot < 0 ? name : name[..dot], StringComparison.OrdinalIgnoreCase)) return false;
        while (dot >= 0)
        {
            int next = name.IndexOfAny(['.', '#'], dot + 1);
            string part = name[(dot + 1)..(next < 0 ? name.Length : next)];
            if (name[dot] == '.' ? !el.ClassList.Contains(part) : el.Id != part) return false;
            dot = next;
        }
        return true;
    }
    bool Applies(IElement element, string[] path)
    {
        if (!Matches(element, path[^1])) return false;
        IElement? parent = element.ParentElement;
        for (int i = path.Length - 2; i >= 0; i--)
        {
            while (parent != null && !Matches(parent, path[i])) parent = parent.ParentElement;
            if (parent == null) return false;
            parent = parent.ParentElement;
        }
        return true;
    }
    public Dictionary<string, string> Style(IElement element)
    {
        var result = new Dictionary<string, string>();
        Dictionary<string, string>? priority = null;
        void Apply(Declarations css)
        {
            foreach (var pair in css.Standard) result[pair.Key] = pair.Value;
            foreach (var pair in css.Priority) (priority ??= new())[pair.Key] = pair.Value;
        }
        foreach (var (path, css, _) in rules)
        {
            if (++cost > 800000) break;
            if (Applies(element, path)) Apply(css);
        }
        if (element.GetAttribute("style") is string inline) Apply(Parse(inline));
        if (priority != null) foreach (var pair in priority) result[pair.Key] = pair.Value;
        if (element.LocalName == "center") result.TryAdd("text-align", "center");
        if (element.LocalName is "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
        {
            result.TryAdd("font-size", element.LocalName switch { "h1" => "30px", "h2" => "25px", "h3" => "21px", _ => "17px" });
            result.TryAdd("font-weight", "600");
            result.TryAdd("line-height", "1.25");
            result.TryAdd("margin-top", "12px"); result.TryAdd("margin-bottom", "8px");
        }
        else if (element.LocalName == "p") result.TryAdd("margin-bottom", "10px");
        else if (element.LocalName == "blockquote") { result.TryAdd("padding-left", "14px"); result.TryAdd("margin-top", "10px"); }
        else if (element.LocalName == "hr") { result["border-top-style"] = "solid"; result["border-top-width"] = "1px"; result.TryAdd("margin-top", "12px"); result.TryAdd("margin-bottom", "12px"); }
        return result;
    }
    static Declarations Parse(string css)
    {
        var declarations = new Declarations();
        if (css.Length > 8000) return declarations;
        foreach (var term in css.Split(';', 130, StringSplitOptions.TrimEntries))
        {
            var sep = term.IndexOf(':');
            if (sep is < 1 or > 42) continue;
            var key = term[..sep].Trim().ToLowerInvariant();
            var val = term[(sep + 1)..].Trim();
            var flag = Important.Match(val);
            var map = flag.Success ? declarations.Priority : declarations.Standard;
            if (flag.Success) val = val[..flag.Index].TrimEnd();
            if (key == "font" && val.Length <= 240 && !val.Contains("url", StringComparison.OrdinalIgnoreCase) && !val.Contains("var(", StringComparison.OrdinalIgnoreCase))
            {
                var shortFont = Font.Match(val);
                if (!shortFont.Success || !Value.IsMatch(shortFont.Groups["family"].Value)) continue;
                map["font-size"] = shortFont.Groups["size"].Value.ToLowerInvariant();
                map["font-family"] = shortFont.Groups["family"].Value;
                map["line-height"] = shortFont.Groups["height"].Success ? shortFont.Groups["height"].Value.ToLowerInvariant() : "normal";
                map["font-style"] = "normal"; map["font-weight"] = "normal";
                foreach (var token in Spaces.Split(shortFont.Groups["tokens"].Value.ToLowerInvariant()))
                {
                    if (token is "italic" or "oblique") map["font-style"] = "italic";
                    else if (token is "bold" or "bolder" or "lighter" || token.Length == 3 && char.IsDigit(token[0])) map["font-weight"] = token;
                }
                continue;
            }
            if (!Value.IsMatch(val) || val.Contains("url", StringComparison.OrdinalIgnoreCase) || val.Contains("var(", StringComparison.OrdinalIgnoreCase)) continue;
            if (key != "font-family") val = val.ToLowerInvariant();
            if (key == "background") key = "background-color";
            if (key == "text-decoration") key = "text-decoration-line";
            if (key == "border-radius") key = "border-top-left-radius";
            if (Props.Contains(key) || Edges.IsMatch(key)) { map[key] = val; continue; }
            string[] parts = Spaces.Split(val);
            if (key is "padding" or "margin" or "border-style" or "border-width" or "border-color")
            {
                if (parts.Length > 4) continue;
                for (int i = 0; i < 4; i++)
                {
                    var v = parts.Length == 1 ? parts[0] : i == 3 ? parts[parts.Length == 4 ? 3 : 1] : parts[i % parts.Length];
                    string name = key.StartsWith("border-") ? "border-" + Sides[i] + key[6..] : key + "-" + Sides[i];
                    map[name] = v;
                }
            }
            else if (key == "border" || Sides.Any(side => key == "border-" + side))
            {
                foreach (var side in Sides.Where(s => key == "border" || key == "border-" + s))
                {
                    string pre = "border-" + side + "-";
                    foreach (string part in parts)
                    {
                        if (part is "none" or "solid" or "dashed" or "dotted" or "hidden" or "double") map[pre + "style"] = part;
                        else if (part.EndsWith("px") || part == "0") map[pre + "width"] = part;
                        else if (part.StartsWith('#')) map[pre + "color"] = part;
                    }
                }
            }
        }
        return declarations;
    }

    internal static bool Transparent(Dictionary<string, string> css) =>
        css.TryGetValue("opacity", out var value) &&
        double.TryParse(value.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var opacity) &&
        opacity <= (value.EndsWith('%') ? 1 : 0.01);
    static bool Invisible(Dictionary<string, string> css) => css.GetValueOrDefault("display") == "none" ||
        css.GetValueOrDefault("visibility") is "hidden" or "collapse" || Transparent(css);
    internal static bool Hidden(Dictionary<string, string> css) => Invisible(css) ||
        css.GetValueOrDefault("max-height") is "0" or "0px";

    // Some icons overflow a zero-sized positioning wrapper into an explicitly
    // sized parent. Only unwrap that one image. Hidden preheaders, clipped
    // boxes and arbitrary children must stay out of the scene and fetch list.
    internal IElement? OverflowImage(IElement wrapper, Dictionary<string, string> style)
    {
        if (wrapper.LocalName != "div" || Invisible(style) ||
            style.GetValueOrDefault("max-width") is not ("0" or "0px") ||
            style.GetValueOrDefault("max-height") is not ("0" or "0px") ||
            style.Any(p => p.Key.StartsWith("overflow", StringComparison.Ordinal) && p.Value != "visible") ||
            wrapper.ParentElement is not { } parent || wrapper.ChildElementCount != 1 ||
            wrapper.FirstElementChild is not { LocalName: "img" } img ||
            !string.IsNullOrWhiteSpace(wrapper.TextContent)) return null;
        var box = Style(parent);
        var picture = Style(img);
        static int Pixels(string? length) => length != null &&
            int.TryParse(length.EndsWith("px") ? length[..^2] : length, NumberStyles.None,
                CultureInfo.InvariantCulture, out int result) ? result : 0;
        foreach (string side in new[] { "width", "height" })
        {
            int outer = Pixels(box.GetValueOrDefault(side) ?? parent.GetAttribute(side));
            int inner = Pixels(picture.GetValueOrDefault(side) ?? img.GetAttribute(side));
            if (inner < 3 || inner > outer || Tiny(box.GetValueOrDefault("max-" + side))) return null;
        }
        return img;
    }
    internal static bool Tiny(string? length)
    {
        if (length == null) return false;
        var value = length.Trim().ToLowerInvariant();
        var unit = value.EndsWith('%') ? "%" : value.EndsWith("pt") ? "pt" : value.EndsWith("px") ? "px" : "";
        return double.TryParse(value.AsSpan(0, value.Length - unit.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            && n >= 0 && n <= (unit switch { "%" => 0, "pt" => 1.5, _ => 2 });
    }
}
