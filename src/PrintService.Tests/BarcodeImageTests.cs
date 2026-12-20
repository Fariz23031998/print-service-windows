using System.Drawing;
using PrintService.Rendering;
using Xunit;

namespace PrintService.Tests;

public class BarcodeImageTests
{
    [Theory]
    [InlineData("4006381333931", true)]
    [InlineData("4601234567893", true)]
    [InlineData("4006381333932", false)]
    [InlineData("400638133393", false)]
    [InlineData("40063813339a1", false)]
    public void IsValidEan13_checks_length_digits_and_check_digit(string code, bool expected)
    {
        Assert.Equal(expected, BarcodeImage.IsValidEan13(code));
    }

    [Fact]
    public void EncodeEan13_has_guards_and_95_modules()
    {
        var modules = BarcodeImage.EncodeEan13("4006381333931");

        Assert.Equal(95, modules.Length);
        Assert.StartsWith("101", modules);
        Assert.Equal("01010", modules.Substring(45, 5));
        Assert.EndsWith("101", modules);
        // First digit 4 => parity LGLLGG; second digit 0 in L-code.
        Assert.Equal("0001101", modules.Substring(3, 7));
        // Third digit 0 in G-code.
        Assert.Equal("0100111", modules.Substring(10, 7));
        // Last digit 1 in R-code.
        Assert.Equal("1100110", modules.Substring(85, 7));
    }

    [Fact]
    public void Code128_patterns_have_valid_widths()
    {
        Assert.Equal(107, BarcodeImage.Code128Patterns.Length);
        for (var i = 0; i < 106; i++)
        {
            Assert.Equal(11, BarcodeImage.Code128Patterns[i].Sum(ch => ch - '0'));
        }
        Assert.Equal(13, BarcodeImage.Code128Patterns[106].Sum(ch => ch - '0'));
    }

    [Fact]
    public void Code128_uses_code_c_for_digit_pairs()
    {
        Assert.Equal([105, 12, 34, 82, 106], BarcodeImage.Code128Values("1234"));
    }

    [Fact]
    public void Code128_uses_code_b_for_text_and_short_digit_runs()
    {
        Assert.Equal([104, 33, 34, 17, 18, 19, 106], BarcodeImage.Code128Values("AB12"));
    }

    [Fact]
    public void Code128_switches_to_code_c_for_trailing_digit_runs()
    {
        var codes = BarcodeImage.Code128Values("AB123456")!;
        Assert.Equal([104, 33, 34, 99, 12, 34, 56], codes.Take(7));
        Assert.Equal(106, codes[^1]);
    }

    [Fact]
    public void Code128_odd_digit_run_keeps_first_digit_in_code_b()
    {
        var codes = BarcodeImage.Code128Values("12345")!;
        Assert.Equal([104, 17, 99, 23, 45], codes.Take(5));
    }

    [Fact]
    public void Non_ascii_text_is_not_encodable()
    {
        Assert.Null(BarcodeImage.Code128Values("Молоко"));
        Assert.Equal("", BarcodeImage.ToPngDataUri("Молоко"));
        Assert.Equal("", BarcodeImage.ToPngDataUri("  "));
    }

    [Fact]
    public void Png_is_pure_black_and_white_and_pixel_aligned()
    {
        var uri = BarcodeImage.ToPngDataUri("4006381333931");
        Assert.StartsWith("data:image/png;base64,", uri);

        var bytes = Convert.FromBase64String(uri["data:image/png;base64,".Length..]);
        using var stream = new MemoryStream(bytes);
        using var image = new Bitmap(stream);

        var expectedWidth = (95 + BarcodeImage.QuietModules * 2) * BarcodeImage.ModulePx;
        Assert.Equal(expectedWidth, image.Width);
        Assert.Equal(BarcodeImage.BarHeightPx + BarcodeImage.MarginPx * 2, image.Height);

        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = image.GetPixel(x, y);
                Assert.True(
                    pixel.ToArgb() == Color.Black.ToArgb() || pixel.ToArgb() == Color.White.ToArgb(),
                    $"Pixel {x},{y} is {pixel}");
            }
        }

        var row = image.Height / 2;
        var decoded = new char[95];
        for (var m = 0; m < 95; m++)
        {
            var x0 = (BarcodeImage.QuietModules + m) * BarcodeImage.ModulePx;
            var black = image.GetPixel(x0, row).ToArgb() == Color.Black.ToArgb();
            for (var dx = 1; dx < BarcodeImage.ModulePx; dx++)
            {
                Assert.Equal(black, image.GetPixel(x0 + dx, row).ToArgb() == Color.Black.ToArgb());
            }
            decoded[m] = black ? '1' : '0';
        }
        Assert.Equal(BarcodeImage.EncodeEan13("4006381333931"), new string(decoded));
        Assert.Equal(Color.White.ToArgb(), image.GetPixel(0, row).ToArgb());
        Assert.Equal(Color.White.ToArgb(), image.GetPixel(image.Width / 2, 0).ToArgb());
    }

    [Fact]
    public void Repeated_codes_return_cached_uri()
    {
        var first = BarcodeImage.ToPngDataUri("ART-1");
        var second = BarcodeImage.ToPngDataUri("ART-1");
        Assert.Same(first, second);
    }
}
