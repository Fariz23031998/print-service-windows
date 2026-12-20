using System.Drawing;
using System.Drawing.Imaging;
using PrintService.Printing;
using PrintService.Rendering;
using Xunit;

namespace PrintService.Tests;

public class MonochromeConverterTests
{
    [Fact]
    public void ToMonochrome_all_white_produces_1bpp_white_with_matching_dimensions_and_dpi()
    {
        using var src = new Bitmap(13, 7, PixelFormat.Format32bppArgb);
        src.SetResolution(203, 203);
        using (var g = Graphics.FromImage(src))
        {
            g.Clear(Color.White);
        }

        using var mono = MonochromeConverter.ToMonochrome(src);

        Assert.Equal(PixelFormat.Format1bppIndexed, mono.PixelFormat);
        Assert.Equal(13, mono.Width);
        Assert.Equal(7, mono.Height);
        Assert.Equal(203, (int)Math.Round(mono.HorizontalResolution));
        Assert.Equal(203, (int)Math.Round(mono.VerticalResolution));

        for (var y = 0; y < mono.Height; y++)
        {
            for (var x = 0; x < mono.Width; x++)
            {
                var pixel = mono.GetPixel(x, y);
                Assert.Equal((byte)255, pixel.R);
                Assert.Equal((byte)255, pixel.G);
                Assert.Equal((byte)255, pixel.B);
            }
        }
    }

    [Fact]
    public void ToMonochrome_all_black_produces_1bpp_black_with_matching_dimensions()
    {
        using var src = new Bitmap(13, 7, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(src))
        {
            g.Clear(Color.Black);
        }

        using var mono = MonochromeConverter.ToMonochrome(src);

        Assert.Equal(PixelFormat.Format1bppIndexed, mono.PixelFormat);
        Assert.Equal(13, mono.Width);
        Assert.Equal(7, mono.Height);

        for (var y = 0; y < mono.Height; y++)
        {
            for (var x = 0; x < mono.Width; x++)
            {
                var pixel = mono.GetPixel(x, y);
                Assert.Equal((byte)0, pixel.R);
                Assert.Equal((byte)0, pixel.G);
                Assert.Equal((byte)0, pixel.B);
            }
        }
    }

    [Fact]
    public void ToMonochrome_splits_mid_grey_pixels_at_threshold()
    {
        using var src = new Bitmap(2, 1, PixelFormat.Format32bppArgb);
        src.SetPixel(0, 0, Color.FromArgb(255, 159, 159, 159));
        src.SetPixel(1, 0, Color.FromArgb(255, 160, 160, 160));

        using var mono = MonochromeConverter.ToMonochrome(src, threshold: 160);

        Assert.Equal(PixelFormat.Format1bppIndexed, mono.PixelFormat);
        Assert.Equal((byte)0, mono.GetPixel(0, 0).R);
        Assert.Equal((byte)255, mono.GetPixel(1, 0).R);
    }

    [Fact]
    public void ToMonochrome_composites_transparent_pixels_onto_white()
    {
        using var src = new Bitmap(3, 1, PixelFormat.Format32bppArgb);
        src.SetPixel(0, 0, Color.FromArgb(0, 0, 0, 0));     // fully transparent black -> white
        src.SetPixel(1, 0, Color.FromArgb(64, 0, 0, 0));    // ~25% black on white (~191) -> white
        src.SetPixel(2, 0, Color.FromArgb(192, 0, 0, 0));   // ~75% black on white (~64) -> black

        using var mono = MonochromeConverter.ToMonochrome(src, threshold: 160);

        Assert.Equal((byte)255, mono.GetPixel(0, 0).R);
        Assert.Equal((byte)255, mono.GetPixel(1, 0).R);
        Assert.Equal((byte)0, mono.GetPixel(2, 0).R);
    }

    [Fact]
    public void GetDpi_honors_override_and_kind_defaults()
    {
        Assert.Equal(300, WindowsPrinter.GetDpi(null, 300, "label"));
        Assert.Equal(203, WindowsPrinter.GetDpi(null, 0, "label"));
        Assert.Equal(203, WindowsPrinter.GetDpi(null, 0, "receipt"));
        Assert.Equal(300, WindowsPrinter.GetDpi(null, 0, "invoice"));
    }
}
