using System.Globalization;

namespace Letter;

// Match Letter's light and dark paper and preserve high-contrast sender
// colors. Any unrecognized CSS color falls back to the inherited palette.
internal readonly record struct Tone(int R, int G, int B)
{
    public static Tone Paper(bool dark) => dark ? new(32, 36, 33) : new(255, 254, 250);
    public static Tone Ink(bool dark) => dark ? new(237, 237, 231) : new(33, 30, 24);
    public override string ToString() => $"#{R:x2}{G:x2}{B:x2}";
    int Chroma => Math.Max(R, Math.Max(G, B)) - Math.Min(R, Math.Min(G, B));
    static double Y(int n) { double v = n / 255.0; return v < .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4); }
    double Lum => .2126 * Y(R) + .7152 * Y(G) + .0722 * Y(B);
    public double Contrast(Tone other) => (Math.Max(Lum, other.Lum) + .05) / (Math.Min(Lum, other.Lum) + .05);
    Tone Blend(Tone to, double part) => new((int)Math.Round(R * (1 - part) + to.R * part), (int)Math.Round(G * (1 - part) + to.G * part), (int)Math.Round(B * (1 - part) + to.B * part));
    public Tone Panel(bool dark)
    {
        if (Lum > .965) return Paper(dark);
        if (!dark || Lum < .32 || Chroma > 120) return this;
        return Paper(true).Blend(this, Math.Min(.35, .13 + (.965 - Lum) * 1.25));
    }
    public Tone Legible(Tone bg, bool dark)
    {
        if (Contrast(bg) >= 4.45) return this;
        var goal = bg.Lum > .18 ? new Tone(16, 20, 15) : Ink(true);
        if (dark && Chroma < 46 && Lum < .07 && goal == Ink(true)) return goal.Blend(bg, Math.Min(.12, Lum * 2.5));
        for (int i = 1; i <= 10; i++)
        {
            var c = Blend(goal, i * .1);
            if (c.Contrast(bg) >= (Chroma > 45 ? 4.6 : 6)) return c;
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
            "red" => new(210, 0, 0),
            "blue" => new(0, 50, 220),
            "green" => new(0, 128, 0),
            "navy" => new(0, 0, 128),
            "yellow" => new(255, 255, 0),
            _ => null
        };
    }
}
