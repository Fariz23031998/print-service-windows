using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PrintService.Rendering;

public static class MonochromeConverter
{
    public static Bitmap ToMonochrome(Bitmap source, int threshold = 160)
    {
        ArgumentNullException.ThrowIfNull(source);

        var width = source.Width;
        var height = source.Height;
        using var ownedArgb = source.PixelFormat == PixelFormat.Format32bppArgb
            ? null
            : source.Clone(new Rectangle(0, 0, width, height), PixelFormat.Format32bppArgb);
        var argb = ownedArgb ?? source;

        var mono = new Bitmap(width, height, PixelFormat.Format1bppIndexed);
        try
        {
            var palette = mono.Palette;
            palette.Entries[0] = Color.Black;
            palette.Entries[1] = Color.White;
            mono.Palette = palette;

            if (source.HorizontalResolution > 0 && source.VerticalResolution > 0)
            {
                mono.SetResolution(source.HorizontalResolution, source.VerticalResolution);
            }

            var rect = new Rectangle(0, 0, width, height);
            var srcData = argb.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData? dstData = null;
            try
            {
                dstData = mono.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format1bppIndexed);
                var srcRow = new byte[width * 4];
                var dstRowBytes = (width + 7) >> 3;
                var dstRow = new byte[dstRowBytes];
                var scaledThreshold = threshold * 1000;

                for (var y = 0; y < height; y++)
                {
                    Marshal.Copy(IntPtr.Add(srcData.Scan0, y * srcData.Stride), srcRow, 0, srcRow.Length);
                    Array.Clear(dstRow, 0, dstRowBytes);

                    for (var x = 0; x < width; x++)
                    {
                        var offset = x * 4;
                        int b = srcRow[offset];
                        int g = srcRow[offset + 1];
                        int r = srcRow[offset + 2];
                        int a = srcRow[offset + 3];

                        if (a < 255)
                        {
                            var invA = 255 - a;
                            r = (r * a + 255 * invA + 127) / 255;
                            g = (g * a + 255 * invA + 127) / 255;
                            b = (b * a + 255 * invA + 127) / 255;
                        }

                        var luminanceTimes1000 = 299 * r + 587 * g + 114 * b;
                        if (luminanceTimes1000 >= scaledThreshold)
                        {
                            dstRow[x >> 3] |= (byte)(0x80 >> (x & 7));
                        }
                    }

                    Marshal.Copy(dstRow, 0, IntPtr.Add(dstData.Scan0, y * dstData.Stride), dstRowBytes);
                }
            }
            finally
            {
                if (dstData is not null) mono.UnlockBits(dstData);
                argb.UnlockBits(srcData);
            }

            return mono;
        }
        catch
        {
            mono.Dispose();
            throw;
        }
    }
}
