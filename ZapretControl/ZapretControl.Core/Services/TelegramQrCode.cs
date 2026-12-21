using QRCoder;

namespace ZapretControl.Core.Services;

public sealed class QrCodeBitmap
{
    public int Width { get; init; }
    public int Height { get; init; }
    public int Modules { get; init; }
    public int Scale { get; init; }
    /// <summary>BGRA32 pixels, opaque black modules on white background.</summary>
    public byte[] Bgra { get; init; } = Array.Empty<byte>();
}

/// <summary>Offline QR generation for the masked-secret tg://proxy link. Network access is never used here.</summary>
public static class TelegramQrCode
{
    public static QrCodeBitmap Create(string text, int pixelsPerModule = 8)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Нет данных для QR-кода.", nameof(text));
        if (pixelsPerModule is < 2 or > 32) pixelsPerModule = 8;
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var rows = data.ModuleMatrix;
        int modules = rows.Count;
        if (modules == 0 || rows.Any(r => r.Length != modules)) throw new InvalidDataException("QR-генератор вернул некорректную матрицу.");
        int size = modules * pixelsPerModule;
        var pixels = new byte[size * size * 4];
        for (int ry = 0; ry < modules; ry++)
        {
            for (int rx = 0; rx < modules; rx++)
            {
                // ModuleMatrix already contains the required four-module quiet zone.
                bool dark = rows[ry][rx];
                byte value = dark ? (byte)0 : (byte)255;
                for (int dy = 0; dy < pixelsPerModule; dy++)
                {
                    int offset = (((ry * pixelsPerModule + dy) * size) + rx * pixelsPerModule) * 4;
                    for (int dx = 0; dx < pixelsPerModule; dx++)
                    {
                        pixels[offset] = value; pixels[offset + 1] = value; pixels[offset + 2] = value; pixels[offset + 3] = 255;
                        offset += 4;
                    }
                }
            }
        }
        return new QrCodeBitmap { Width = size, Height = size, Modules = modules, Scale = pixelsPerModule, Bgra = pixels };
    }
}
