using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;

namespace ZapretControl.Services;

/// <summary>Owns the unmanaged icon plus the ICO stream backing it; both must stay alive while NotifyIcon uses it.</summary>
public sealed class TrayIconLease : IDisposable
{
    public System.Drawing.Icon Icon { get; }
    private readonly MemoryStream _stream;
    public TrayIconLease(System.Drawing.Icon icon, MemoryStream stream) { Icon = icon; _stream = stream; }
    public void Dispose()
    {
        try { Icon.Dispose(); } catch { }
        try { _stream.Dispose(); } catch { }
    }
}

/// <summary>
/// Runtime tinted tray icons: the same Z tile as the window logo, rendered by WPF into a
/// multi-frame PNG-in-ICO (16/20/24/32/48/64) for the active accent. No static per-theme
/// ICO assets are needed, so custom HEX accents are supported too.
/// </summary>
public static class TrayIconFactory
{
    private static readonly int[] FrameSizes = { 16, 20, 24, 32, 48, 64 };
    private static readonly Geometry ZGeometry = Geometry.Parse("M7 7 H17 L7 17 H17");
    private static readonly Color AttentionAmber = Color.FromRgb(255, 181, 69);
    private static readonly Color DarkOutline = Color.FromRgb(10, 15, 21);

    public static TrayIconLease Create(AccentPalette palette, TrayVisualState state)
    {
        byte[] ico;
        using (var stream = new MemoryStream())
        {
            var frames = FrameSizes.Select(size => (Size: size, Data: EncodePng(Render(palette, state, size)))).ToArray();
            using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)frames.Length);
            int offset = 6 + frames.Length * 16;
            foreach (var frame in frames)
            {
                writer.Write((byte)(frame.Size >= 256 ? 0 : frame.Size)); writer.Write((byte)(frame.Size >= 256 ? 0 : frame.Size));
                writer.Write((byte)0); writer.Write((byte)0); writer.Write((ushort)1); writer.Write((ushort)32);
                writer.Write((uint)frame.Data.Length); writer.Write((uint)offset);
                offset += frame.Data.Length;
            }
            foreach (var frame in frames) writer.Write(frame.Data);
            writer.Flush();
            ico = stream.ToArray();
        }
        var backing = new MemoryStream(ico, writable: false);
        int wanted;
        try { wanted = System.Windows.Forms.SystemInformation.SmallIconSize.Width; } catch { wanted = 16; }
        int chosen = FrameSizes.FirstOrDefault(s => s >= wanted, FrameSizes[^1]);
        try
        {
            var icon = new System.Drawing.Icon(backing, new System.Drawing.Size(chosen, chosen));
            return new TrayIconLease(icon, backing);
        }
        catch
        {
            backing.Dispose();
            throw;
        }
    }

    public static void SavePreview(string directory, AccentPalette? palette = null, int size = 128)
    {
        Directory.CreateDirectory(directory);
        palette ??= AccentTheme.Current;
        foreach (var state in new[] { TrayVisualState.Running, TrayVisualState.Stopped, TrayVisualState.Attention })
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(Render(palette, state, size)));
            using var fs = File.Create(Path.Combine(directory, $"tray-{state.ToString().ToLowerInvariant()}.png"));
            encoder.Save(fs);
        }
    }

    public static RenderTargetBitmap Render(AccentPalette p, TrayVisualState state, int size)
    {
        if (size is < 12 or > 512) throw new ArgumentOutOfRangeException(nameof(size));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            double pad = Math.Max(0.55, size * 0.035);
            double inner = size - pad * 2;
            double radius = inner * 0.26;
            var rect = new Rect(pad, pad, inner, inner);
            if (state == TrayVisualState.Stopped)
            {
                // Dim tinted tile + accent outline/Z: clearly visible both as "off" and in the current theme.
                var fill = new SolidColorBrush(p.Soft);
                var outline = new Pen(new SolidColorBrush(p.Border), Math.Max(1.0, size * 0.065));
                dc.DrawRoundedRectangle(fill, outline, rect, radius, radius);
                DrawZ(dc, p, size, pad, new SolidColorBrush(p.Base));
            }
            else
            {
                var tile = new LinearGradientBrush(p.BrandStart, p.BrandEnd, new Point(0, 0), new Point(1, 1));
                dc.DrawRoundedRectangle(tile, null, rect, radius, radius);
                DrawZ(dc, p, size, pad, new SolidColorBrush(p.Ink));
                if (state == TrayVisualState.Attention)
                {
                    double cx = size * 0.79, cy = size * 0.79, r = size * 0.155;
                    dc.DrawEllipse(new SolidColorBrush(AttentionAmber), new Pen(new SolidColorBrush(DarkOutline), Math.Max(1.0, size * 0.07)), new Point(cx, cy), r, r);
                }
            }
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static void DrawZ(DrawingContext dc, AccentPalette p, int size, double pad, Brush stroke)
    {
        double inner = size - pad * 2;
        double scale = inner / 22.0 * 1.10;
        double offset = pad + (inner - 22.0 * scale) / 2.0;
        dc.PushTransform(new TranslateTransform(offset, offset));
        dc.PushTransform(new ScaleTransform(scale, scale));
        var pen = new Pen(stroke, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.DrawGeometry(null, pen, ZGeometry);
        dc.Pop(); dc.Pop();
    }

    private static byte[] EncodePng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }
}
