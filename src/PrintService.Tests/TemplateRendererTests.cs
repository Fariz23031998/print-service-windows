using System.Text.Json;
using PrintService.Rendering;
using Xunit;

namespace PrintService.Tests;

public class TemplateRendererTests
{
    private static string Render(string html, string json)
    {
        using var data = JsonDocument.Parse(json);
        return TemplateRenderer.Render(html, data.RootElement);
    }

    [Fact]
    public void ResolveHtml_keeps_prerendered_markup()
    {
        using var data = JsonDocument.Parse("{\"name\":\"Tea\"}");
        var html = TemplateRenderer.ResolveHtml("<div>{{ name }}</div>", "{{ name }}", data.RootElement);

        Assert.Equal("<div>{{ name }}</div>", html);
    }

    [Fact]
    public void ResolveHtml_renders_template_when_html_is_missing()
    {
        using var data = JsonDocument.Parse("{\"name\":\"Tea\"}");
        var html = TemplateRenderer.ResolveHtml("  ", "{{ name }}", data.RootElement);

        Assert.Equal("Tea", html);
    }

    [Fact]
    public void ResolveHtml_fills_code_placeholders_in_prerendered_markup()
    {
        using var data = JsonDocument.Parse("{\"barcode\":\"4006381333931\"}");
        var html = TemplateRenderer.ResolveHtml(
            "<img src=\"{{ barcode_src }}\"><img src=\"{{qr_src}}\"><b>{{ name }}</b>",
            "",
            data.RootElement);

        Assert.Contains("src=\"data:image/png;base64,", html);
        Assert.DoesNotContain("barcode_src", html);
        Assert.DoesNotContain("qr_src", html);
        Assert.Contains("<b>{{ name }}</b>", html);
    }

    [Fact]
    public void Injects_barcode_src_only_when_template_uses_it()
    {
        var html = Render("<img src=\"{{ barcode_src }}\">", "{\"barcode\":\"4006381333931\"}");
        Assert.Equal(
            $"<img src=\"{BarcodeImage.ToPngDataUri("4006381333931")}\">",
            html);

        Assert.Equal("4006381333931", Render("{{ barcode }}", "{\"barcode\":\"4006381333931\"}"));
    }

    [Fact]
    public void Barcode_src_falls_back_to_code_and_sku()
    {
        var fromCode = Render("{{ barcode_src }}", "{\"code\":\"1001\"}");
        var fromSku = Render("{{ barcode_src }}", "{\"sku\":\"ART-1\"}");

        Assert.Equal(BarcodeImage.ToPngDataUri("1001"), fromCode);
        Assert.Equal(BarcodeImage.ToPngDataUri("ART-1"), fromSku);
    }

    [Fact]
    public void Provided_barcode_src_is_kept()
    {
        var html = Render("{{ barcode_src }}", "{\"barcode\":\"1\",\"barcode_src\":\"data:image/png;base64,AAA\"}");
        Assert.Equal("data:image/png;base64,AAA", html);
    }

    [Fact]
    public void Injects_qr_src_from_barcode()
    {
        var html = Render("{{ qr_src }}", "{\"barcode\":\"4006381333931\"}");
        Assert.Equal(QrImage.ToPngDataUri("4006381333931"), html);
    }

    [Theory]
    [InlineData("123456", "123 456")]
    [InlineData("123000.23433", "123 000.23")]
    [InlineData("12000", "12 000")]
    [InlineData("1234.567", "1 234.57")]
    [InlineData("-1234.5", "-1 234.50")]
    [InlineData("", "")]
    [InlineData("abc", "")]
    public void FormatNumber_matches_frontend(string price, string expected)
    {
        Assert.Equal(expected, Render("{{formatNumber price}}", $"{{\"price\":\"{price}\"}}"));
    }

    [Fact]
    public void FormatNumber_accepts_json_numbers()
    {
        Assert.Equal("1 234 567", Render("{{formatNumber price}}", "{\"price\":1234567}"));
    }

    [Theory]
    [InlineData("12000.12", "# ##0.00", "12 000.12")]
    [InlineData("12000", "# ##0.00", "12 000.00")]
    [InlineData("12000.4", "# ##0", "12 000")]
    [InlineData("12000.23", "#,##0.00", "12,000.23")]
    [InlineData("12000.23", "#.##0,00", "12.000,23")]
    [InlineData("12000.1234", "0.000", "12000.123")]
    [InlineData("12000", "# ##0.##", "12 000")]
    [InlineData("12000.5", "# ##0.##", "12 000.5")]
    [InlineData("1234567", "#,##0", "1,234,567")]
    [InlineData("-1234.5", "#,##0.00", "-1,234.50")]
    [InlineData("0.5", "# ##0.00", "0.50")]
    [InlineData("12000", "# ##0 сум", "12 000 сум")]
    [InlineData("12000.12", "", "12 000.12")]
    [InlineData("12000.12", "abc", "12 000.12")]
    [InlineData("abc", "# ##0", "")]
    public void FormatNumber_applies_pattern(string price, string pattern, string expected)
    {
        Assert.Equal(expected, Render($"{{{{formatNumber price \"{pattern}\"}}}}", $"{{\"price\":\"{price}\"}}"));
    }

    [Fact]
    public void RenderText_does_not_escape()
    {
        using var data = JsonDocument.Parse("{\"name\":\"Milk & <Co>\",\"price\":12000.5}");
        Assert.Equal("Milk & <Co>", TemplateRenderer.RenderText("{{ name }}", data.RootElement));
        Assert.Equal("12,000.50", TemplateRenderer.RenderText("{{formatNumber price \"#,##0.00\"}}", data.RootElement));
        Assert.Equal("12", TemplateRenderer.RenderText("{{numberPart price 0 -3}}", data.RootElement));
    }

    [Theory]
    [InlineData("{{numberPart price 0 3}}", "123")]
    [InlineData("{{numberPart price 3 6}}", "000")]
    [InlineData("{{numberPart price -3}}", "000")]
    [InlineData("{{numberPart price 0 -3}}", "123")]
    [InlineData("{{numberPart price 10}}", "")]
    [InlineData("{{numberPart price}}", "")]
    public void NumberPart_slices_whole_digits(string template, string expected)
    {
        Assert.Equal(expected, Render(template, "{\"price\":\"123000.99\"}"));
    }

    [Theory]
    [InlineData("4/13/2023", "{{formatDate date}}", "13.04.2023")]
    [InlineData("4/13/2023", "{{formatDate date \"DD.MM.YYYY\"}}", "13.04.2023")]
    [InlineData("4/13/2023", "{{formatDate date \"MM/DD/YYYY\"}}", "04/13/2023")]
    [InlineData("13.4.2023", "{{formatDate date \"YYYY-MM-DD\"}}", "2023-04-13")]
    [InlineData("2023-04-13T10:00:00Z", "{{formatDate date \"D.M.YYYY\"}}", "13.4.2023")]
    [InlineData("2/30/2023", "{{formatDate date}}", "")]
    [InlineData("", "{{formatDate date}}", "")]
    public void FormatDate_parses_label_formats(string date, string template, string expected)
    {
        Assert.Equal(expected, Render(template, $"{{\"date\":\"{date}\"}}"));
    }

    [Fact]
    public void Escapes_text_values()
    {
        var html = Render("<div title=\"{{ name }}\">{{ name }}</div>", "{\"name\":\"Milk <1L> & \\\"Co\\\" 'x'\"}");
        Assert.Equal(
            "<div title=\"Milk &lt;1L&gt; &amp; &quot;Co&quot; &#x27;x&#x27;\">Milk &lt;1L&gt; &amp; &quot;Co&quot; &#x27;x&#x27;</div>",
            html);
    }

    [Fact]
    public void Triple_stash_is_still_escaped()
    {
        Assert.Equal("&lt;b&gt;", Render("{{{ name }}}", "{\"name\":\"<b>\"}"));
        Assert.Equal("&lt;b&gt;", Render("{{& name }}", "{\"name\":\"<b>\"}"));
    }

    [Fact]
    public void Image_urls_keep_query_ampersands()
    {
        var html = Render("<img src=\"{{ image_src }}\">", "{\"image_src\":\"https://cdn.test/a.png?w=1&h=2\"}");
        Assert.Equal("<img src=\"https://cdn.test/a.png?w=1&h=2\">", html);
    }

    [Fact]
    public void Unmatched_logo_helper_is_stripped()
    {
        Assert.Equal("<div></div>", Render("<div>{{logoImg \"Primary\" 48}}</div>", "{}"));
    }

    [Fact]
    public void For_loops_still_render()
    {
        var html = Render("{{ for item in items }}[{{ item.name }}]{{ end }}", "{\"items\":[{\"name\":\"A\"},{\"name\":\"B\"}]}");
        Assert.Equal("[A][B]", html);
    }
}
