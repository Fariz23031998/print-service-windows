using System.Text.Json;
using PrintService.Rendering;
using Xunit;

namespace PrintService.Tests;

public class TemplateRendererTests
{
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
}
