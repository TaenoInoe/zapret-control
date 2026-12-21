namespace ZapretControl.Core.Services;

public readonly record struct RgbColor(byte R, byte G, byte B);

/// <summary>WCAG 2.x relative luminance / contrast helpers used to choose readable ink on bright accent surfaces.</summary>
public static class ColorContrast
{
    // Near-black and near-white candidates. The one with the higher contrast against the actual background wins.
    public static readonly RgbColor DarkInk = new(5, 10, 13);
    public static readonly RgbColor LightInk = new(247, 250, 252);

    public static double RelativeLuminance(RgbColor c)
    {
        static double Linear(byte b)
        {
            double v = b / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    public static double ContrastRatio(RgbColor a, RgbColor b)
    {
        double la = RelativeLuminance(a), lb = RelativeLuminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    public static double ContrastRatio(RgbColor background, string hexInk)
    {
        string s = hexInk.Trim().TrimStart('#');
        if (s.Length != 6) return 0;
        return ContrastRatio(background, new RgbColor(Convert.ToByte(s[..2], 16), Convert.ToByte(s.Substring(2, 2), 16), Convert.ToByte(s.Substring(4, 2), 16)));
    }

    /// <summary>Auto-selects readably dark or light text. Bright turquoise/lime/yellow get black-ish ink; dark accents get light ink.</summary>
    public static RgbColor ChooseInk(RgbColor background)
        => ContrastRatio(background, DarkInk) >= ContrastRatio(background, LightInk) ? DarkInk : LightInk;
}
