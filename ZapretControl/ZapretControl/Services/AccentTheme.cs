using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ZapretControl.Core.Services;

namespace ZapretControl.Services;

/// <summary>A complete accent palette: one bright signal colour plus dark tinted surfaces derived from it.</summary>
public sealed class AccentPalette
{
    public string Title { get; init; } = "";
    public Color Base { get; init; }
    public Color Hover { get; init; }
    public Color Pressed { get; init; }
    public Color Ink { get; init; }
    public Color Soft { get; init; }
    public Color Border { get; init; }
    public Color BrandStart { get; init; }
    public Color BrandEnd { get; init; }
    public Color HeroTint { get; init; }
    public Color OrbLight { get; init; }
    public Color OrbMid { get; init; }
    public Color OrbDark { get; init; }
    public string BaseHex => AccentTheme.ToHex(Base);
    public bool IsPreset { get; init; }
}

/// <summary>
/// Runtime accent engine. All accent-dependent XAML references use DynamicResource, so replacing the
/// brushes in Application.Resources recolours every open view instantly without recreating windows.
/// </summary>
public static class AccentTheme
{
    public static readonly IReadOnlyList<AccentPalette> Presets = new List<AccentPalette>
    {
        Make("Лайм", "#C9F76B", "#D7FF86", "#A8DA4E", "#0D1708", "#1D2E22", "#395234", "#D6FF7A", "#6FE8B4", "#17261E", "#E4FF9A", "#6FE8B4", "#2A7A69"),
        Make("Циан", "#55E6F5", "#82F0FB", "#32C9DD", "#06191D", "#122A32", "#2C5A66", "#9AF7FF", "#2BCFE8", "#142831", "#BDFBFF", "#55E6F5", "#18778A"),
        Make("Фиолетовый", "#B99CFF", "#D0BCFF", "#9C7EEB", "#160D2C", "#241D3A", "#504083", "#DCCBFF", "#8C6BF3", "#221A39", "#E9DEFF", "#B99CFF", "#5B439F"),
        Make("Голубой", "#6FB5FF", "#96CDFF", "#4F98F0", "#07172B", "#15243B", "#315385", "#A9D6FF", "#4A90F2", "#172740", "#CBE7FF", "#6FB5FF", "#2D61AD"),
        Make("Янтарный", "#FFB454", "#FFC97C", "#E99B3A", "#261605", "#332516", "#6E512A", "#FFD690", "#F59C3C", "#2B2117", "#FFE3B7", "#FFB454", "#9A612A"),
        Make("Коралловый", "#FF7A6B", "#FF9A8C", "#E46254", "#2A0D0A", "#341C1B", "#6B3833", "#FFB5A8", "#FF6A5C", "#2B1819", "#FFC4B8", "#FF7A6B", "#9A3D35"),
        Make("Розовый", "#FF82BC", "#FFA2CF", "#E568A5", "#290B1B", "#341B2A", "#743D5A", "#FFB5D9", "#F362AA", "#2C1A27", "#FFD2E8", "#FF82BC", "#A13F70"),
    };

    public static AccentPalette Current { get; private set; } = Presets[0];
    public static event Action? Changed;

    private static AccentPalette Make(string title, string b, string hover, string pressed, string ink, string soft, string border,
        string brandStart, string brandEnd, string heroTint, string orbLight, string orbMid, string orbDark)
    {
        var baseColor = Hex(b);
        var preferredInk = Hex(ink);
        // Presets keep their slightly tinted ink; if a palette ever becomes too light for it, switch to auto black/white.
        var chosenInk = ColorContrast.ContrastRatio(Rgb(baseColor), Rgb(preferredInk)) >= 4.5 ? preferredInk : FromRgb(ColorContrast.ChooseInk(Rgb(baseColor)));
        return new()
        {
            Title = title, IsPreset = true, Base = baseColor, Hover = Hex(hover), Pressed = Hex(pressed), Ink = chosenInk, Soft = Hex(soft),
            Border = Hex(border), BrandStart = Hex(brandStart), BrandEnd = Hex(brandEnd), HeroTint = Hex(heroTint),
            OrbLight = Hex(orbLight), OrbMid = Hex(orbMid), OrbDark = Hex(orbDark),
        };
    }

    private static RgbColor Rgb(Color c) => new(c.R, c.G, c.B);
    private static Color FromRgb(RgbColor c) => Color.FromRgb(c.R, c.G, c.B);

    private static Color Hex(string value) => (Color)ColorConverter.ConvertFromString(value)!;

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static bool TryNormalizeHex(string? input, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(input)) return false;
        var s = input.Trim().TrimStart('#');
        if (s.Length == 3) s = string.Concat(s[0], s[0], s[1], s[1], s[2], s[2]);
        if (s.Length != 6 || !s.All(Uri.IsHexDigit)) return false;
        normalized = "#" + s.ToUpperInvariant();
        return true;
    }

    private static Color Parse(string hex)
    {
        int v = int.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return Color.FromRgb((byte)((v >> 16) & 0xFF), (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF));
    }

    public static double RelativeLuminance(Color c) => ColorContrast.RelativeLuminance(Rgb(c));
    public static double ContrastRatio(Color background, Color foreground) => ColorContrast.ContrastRatio(Rgb(background), Rgb(foreground));

    /// <summary>Rejects very dark colours that would be unreadable as an accent on the graphite background.</summary>
    public static bool IsReadableOnDark(Color c) => RelativeLuminance(c) >= 0.16;

    public static bool IsReadableHex(string hex) => TryNormalizeHex(hex, out var n) && IsReadableOnDark(Parse(n));

    public static AccentPalette Resolve(string? value)
    {
        if (!TryNormalizeHex(value, out var hex)) return Presets[0];
        var preset = Presets.FirstOrDefault(p => p.BaseHex.Equals(hex, StringComparison.OrdinalIgnoreCase));
        if (preset is not null) return preset;
        var baseColor = Parse(hex);
        if (!IsReadableOnDark(baseColor)) return Presets[0];
        return FromCustom(baseColor);
    }

    public static AccentPalette FromCustom(Color c)
    {
        RgbToHsl(c, out double h, out double s, out double l);
        return new AccentPalette
        {
            Title = "Свой цвет", IsPreset = false, Base = c,
            Hover = FromHsl(h, Math.Min(1, s * 0.92), Math.Clamp(l + 0.075, 0, 0.94)),
            Pressed = FromHsl(h, s, Math.Clamp(l - 0.11, 0.25, 1)),
            // Automatic black/white ink: a custom bright turquoise/lime gets dark text, a darker readable accent gets light text.
            Ink = FromRgb(ColorContrast.ChooseInk(Rgb(c))),
            Soft = FromHsl(h, Math.Clamp(s * 0.42, 0.26, 0.42), 0.145),
            Border = FromHsl(h, Math.Clamp(s * 0.42, 0.26, 0.44), 0.285),
            BrandStart = FromHsl(h, Math.Min(1, s * 0.95), 0.84),
            BrandEnd = FromHsl(h, Math.Min(1, s * 0.90), 0.60),
            HeroTint = FromHsl(h, Math.Clamp(s * 0.35, 0.20, 0.34), 0.115),
            OrbLight = FromHsl(h, Math.Min(1, s * 0.85), 0.86),
            OrbMid = FromHsl(h, Math.Min(1, s), 0.68),
            OrbDark = FromHsl(h, Math.Clamp(s * 0.70, 0.30, 0.75), 0.34),
        };
    }

    public static AccentPalette Next(AccentPalette current)
    {
        int i = Presets.ToList().FindIndex(p => p.BaseHex.Equals(current.BaseHex, StringComparison.OrdinalIgnoreCase));
        return Presets[(i + 1 + Presets.Count) % Presets.Count];
    }

    public static AccentPalette Apply(string? value)
    {
        var palette = Resolve(value);
        ApplyPalette(palette);
        return palette;
    }

    public static void ApplyPalette(AccentPalette p)
    {
        Current = p;
        var app = Application.Current;
        if (app is null) return;
        var res = app.Resources;
        res["Brush.Accent"] = Solid(p.Base);
        res["Brush.AccentHover"] = Solid(p.Hover);
        res["Brush.AccentPressed"] = Solid(p.Pressed);
        res["Brush.AccentInk"] = Solid(p.Ink);
        res["Brush.AccentSoft"] = Solid(p.Soft);
        res["Brush.AccentBorder"] = Solid(p.Border);
        res["Brush.BrandTile"] = Gradient((0, 0), (1, 1), (0.0, p.BrandStart), (1.0, p.BrandEnd));
        res["Brush.OrbRing"] = Gradient((0, 0), (1, 1), (0.0, p.OrbLight), (0.55, p.OrbMid), (1.0, p.OrbDark));
        res["Brush.HeroActive"] = Gradient((0, 0), (1, 0.9), (0.0, p.HeroTint), (0.55, Color.FromRgb(16, 26, 35)), (1.0, Color.FromRgb(16, 25, 34)));
        Changed?.Invoke();
    }

    public static SolidColorBrush Solid(Color c) => new(c);

    private static LinearGradientBrush Gradient((double X, double Y) start, (double X, double Y) end, params (double Offset, Color Color)[] stops)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(start.X, start.Y), EndPoint = new Point(end.X, end.Y) };
        foreach (var (offset, color) in stops) b.GradientStops.Add(new GradientStop(color, offset));
        return b;
    }

    private static void RgbToHsl(Color c, out double h, out double s, out double l)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        h = 0; s = 0; l = (max + min) / 2.0;
        double d = max - min;
        if (d > 1e-9)
        {
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h /= 6.0;
        }
    }

    private static Color FromHsl(double h, double s, double l)
    {
        h = ((h % 1.0) + 1.0) % 1.0;
        s = Math.Clamp(s, 0, 1); l = Math.Clamp(l, 0, 1);
        if (s < 1e-9)
        {
            byte g = (byte)Math.Round(l * 255);
            return Color.FromRgb(g, g, g);
        }
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        double p = 2 * l - q;
        static byte Channel(double p, double q, double t)
        {
            t = ((t % 1.0) + 1.0) % 1.0;
            double v;
            if (t < 1.0 / 6) v = p + (q - p) * 6 * t;
            else if (t < 0.5) v = q;
            else if (t < 2.0 / 3) v = p + (q - p) * (2.0 / 3 - t) * 6;
            else v = p;
            return (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        }
        return Color.FromRgb(Channel(p, q, h + 1.0 / 3), Channel(p, q, h), Channel(p, q, h - 1.0 / 3));
    }
}
