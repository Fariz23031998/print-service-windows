using System.Drawing.Imaging;
using QRCoder;

namespace PrintService.Rendering;

public static class QrImage
{
    public static string ToPngDataUri(string value, int pixelsPerModule = 6)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(value, QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(data);
        var bytes = qr.GetGraphic(pixelsPerModule);
        return "data:image/png;base64," + Convert.ToBase64String(bytes);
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
