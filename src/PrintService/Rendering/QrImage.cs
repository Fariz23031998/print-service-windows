using System.Collections.Concurrent;
using System.Drawing.Imaging;
using QRCoder;

namespace PrintService.Rendering;

public static class QrImage
{
    private const int MaxCacheEntries = 512;
    private static readonly ConcurrentDictionary<(string, int), string> Cache = new();

    public static string ToPngDataUri(string value, int pixelsPerModule = 6)
    {
        var key = (value, pixelsPerModule);
        if (Cache.TryGetValue(key, out var cached)) return cached;

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(value, QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(data);
        var bytes = qr.GetGraphic(pixelsPerModule);
        var uri = "data:image/png;base64," + Convert.ToBase64String(bytes);

        if (Cache.Count >= MaxCacheEntries) Cache.Clear();
        Cache[key] = uri;
        return uri;
    }

    public static Image ToImage(string value, int pixelsPerModule = 6)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(value, QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(data);
        using var stream = new MemoryStream(qr.GetGraphic(pixelsPerModule));
        return Image.FromStream(stream);
    }

    public static void SavePng(Image image, string path)
    {
        image.Save(path, ImageFormat.Png);
    }
}
