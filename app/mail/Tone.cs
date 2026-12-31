using System.Globalization;

namespace Letter;

// Opaque palette colors from the native reader, encoded as 0xAARRGGBB.
internal sealed record ReaderColors(uint Paper, uint Ink, uint Accent);

// Match Letter's light and dark paper and preserve high-contrast sender
// colors. Any unrecognized CSS color falls back to the inherited palette.
internal readonly record struct Tone(int R, int G, int B)
{
    public static Tone Paper(bool dark) => dark ? new(32, 36, 33) : new(255, 254, 250);
    public static Tone Ink(bool dark) => dark ? new(237, 237, 231) : new(33, 30, 24);
    internal static Tone FromArgb(uint value) => new((int)(value >> 16 & 255), (int)(value >> 8 & 255), (int)(value & 255));
    public override string ToString() => $"#{R:x2}{G:x2}{B:x2}";
    internal int Chroma => Math.Max(R, Math.Max(G, B)) - Math.Min(R, Math.Min(G, B));
    static double Y(int n) { double v = n / 255.0; return v < .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4); }
    double Lum => .2126 * Y(R) + .7152 * Y(G) + .0722 * Y(B);
    public double Contrast(Tone other) => (Math.Max(Lum, other.Lum) + .05) / (Math.Min(Lum, other.Lum) + .05);
    Tone Blend(Tone to, double part) => new((int)Math.Round(R * (1 - part) + to.R * part), (int)Math.Round(G * (1 - part) + to.G * part), (int)Math.Round(B * (1 - part) + to.B * part));
    public Tone Panel(bool dark, Tone? paper = null)
    {
        if (Lum > .981) return paper ?? Paper(dark);
        if (!dark || Lum <= .155) return this;
        // Keep near-white letterhead close to the paper. Tinted cards
        // should remain distinct from the page, with the original hue.
        if (Chroma <= 1 && Lum > .58)
        {
            int grey = 39 + (int)Math.Round((255 - R) * .68);
            return new(grey, grey, grey);
        }
        if (Chroma <= 105 && Lum > .36)
        {
            double mean = .2126 * R + .7152 * G + .0722 * B;
            int Shade(int component) => Math.Clamp((int)Math.Round(83 + (component - mean) * .85), 0, 139);
            return new(Shade(R), Shade(G), Shade(B));
        }
        // Darken bright action fills without desaturating their colors.
        // This keeps light text legible on green, orange and yellow buttons.
        double low = 0, high = 1;
        for (int i = 0; i < 10; i++)
        {
            double mid = (low + high) / 2;
            if (Blend(new(0, 0, 0), mid).Lum > .15) low = mid;
            else high = mid;
        }
        return Blend(new(0, 0, 0), high);
    }
    public Tone Legible(Tone bg, bool dark)
    {
        double target = dark && bg.Lum <= .179 ? (Chroma > 45 ? 5.6 : 6.4) : 4.5;
        if (Contrast(bg) >= target) return this;
        var goal = bg.Lum > .179 ? new Tone(0, 0, 0) : new Tone(255, 255, 255);
        if (dark && Chroma < 46 && Lum < .07 && goal.R == 255)
        {
            var neutral = Ink(true).Blend(bg, Math.Min(.14, Lum * 3));
            if (neutral.Contrast(bg) >= target) return neutral;
        }
        for (int i = 1; i <= 10; i++)
        {
            var c = Blend(goal, i * .1);
            if (c.Contrast(bg) >= target) return c;
        }
        return goal;
    }
    public static Tone? Over(string? value, Tone background)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        double alpha = 1;
        if (value.StartsWith('#') && value.Length is 5 or 9)
        {
            if (value.Length == 5) value = $"#{value[1]}{value[1]}{value[2]}{value[2]}{value[3]}{value[3]}{value[4]}{value[4]}";
            if (!byte.TryParse(value.AsSpan(7, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte a)) return null;
            alpha = a / 255d; value = value[..7];
        }
        else if (value.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase) && value.EndsWith(')'))
        {
            var parts = value[5..^1].Split(',');
            if (parts.Length == 4)
            {
                if (!double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out alpha) || !double.IsFinite(alpha)) return null;
                value = $"rgb({parts[0]},{parts[1]},{parts[2]})";
            }
        }
        if (alpha <= 0 || From(value) is not Tone color) return null;
        return alpha >= 1 ? color : background.Blend(color, alpha);
    }
    public static Tone? From(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 96) return null;
        text = text.Trim().ToLowerInvariant();
        if (text.StartsWith('#'))
        {
            if (text.Length == 4) text = $"#{text[1]}{text[1]}{text[2]}{text[2]}{text[3]}{text[3]}";
            if (text.Length == 7 && int.TryParse(text[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int n))
                return new(n >> 16, (n >> 8) & 255, n & 255);
            return null;
        }
        if ((text.StartsWith("rgb(") || text.StartsWith("rgba(")) && text.EndsWith(')'))
        {
            var rgb = text[(text.IndexOf('(') + 1)..^1].Split(',');
            if (rgb.Length == 4 && float.TryParse(rgb[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var alpha) && alpha < .1) return null;
            if (rgb.Length >= 3 && byte.TryParse(rgb[0], out byte r) && byte.TryParse(rgb[1], out byte g) && byte.TryParse(rgb[2], out byte b)) return new(r, g, b);
        }
        return text switch
        {
            "white" => new(255, 255, 255),
            "black" => new(0, 0, 0),
            "gray" or "grey" => new(128, 128, 128),
            "red" => new(255, 0, 0),
            "blue" => new(0, 0, 255),
            "orange" => new(255, 165, 0),
            "purple" => new(128, 0, 128),
            "maroon" => new(128, 0, 0),
            "teal" => new(0, 128, 128),
            "silver" => new(192, 192, 192),
            "aqua" or "cyan" => new(0, 255, 255),
            "magenta" or "fuchsia" => new(255, 0, 255),
            "lime" => new(0, 255, 0),
            "olive" => new(128, 128, 0),
            "green" => new(0, 128, 0),
            "navy" => new(0, 0, 128),
            "yellow" => new(255, 255, 0),
            _ => Named(text)
        };
    }
    static Tone? Named(string text)
    {
        if (!text.All(char.IsAsciiLetter)) return null;
        var c = System.Drawing.Color.FromName(text.Replace("grey", "gray"));
        return c.IsKnownColor && !c.IsSystemColor && c.A == 255 ? new(c.R, c.G, c.B) : null;
    }
}
