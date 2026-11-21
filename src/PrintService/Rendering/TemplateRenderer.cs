using System.Text;
using System.Text.Json;

namespace PrintService.Rendering;

public static class TemplateRenderer
{
    public static string Render(string html, JsonElement data)
    {
        var model = ToObject(data) as Dictionary<string, object?> ?? new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        InjectQr(model);
        return RenderBlock(html, model);
    }

    public static string ResolveHtml(string? renderedHtml, string templateHtml, JsonElement data)
    {
        if (!string.IsNullOrWhiteSpace(renderedHtml))
        {
            return renderedHtml;
        }

        return Render(templateHtml, data);
    }

    private static string RenderBlock(string html, Dictionary<string, object?> model)
    {
        var output = new StringBuilder();
        var i = 0;
        while (i < html.Length)
        {
            var open = html.IndexOf("{{", i, StringComparison.Ordinal);
            if (open < 0)
            {
                output.Append(html.AsSpan(i));
                break;
            }

            output.Append(html.AsSpan(i, open - i));
            var close = html.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                output.Append(html.AsSpan(open));
                break;
            }

            var expr = html[(open + 2)..close].Trim();
            i = close + 2;

            if (expr.StartsWith("for ", StringComparison.OrdinalIgnoreCase))
            {
                var parts = expr.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 4 || !parts[2].Equals("in", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var itemName = parts[1];
                var listPath = parts[3];
                var end = FindEnd(html, i);
                if (end.index < 0)
                {
                    break;
                }

                var inner = html[i..end.index];
                if (Resolve(model, listPath) is List<object?> list)
                {
                    foreach (var item in list)
                    {
                        var child = new Dictionary<string, object?>(model, StringComparer.OrdinalIgnoreCase)
                        {
                            [itemName] = item,
                        };
                        output.Append(RenderBlock(inner, child));
                    }
                }

                i = end.after;
                continue;
            }

            if (expr.Equals("end", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            output.Append(Format(Resolve(model, expr)));
        }

        return output.ToString();
    }

    private static (int index, int after) FindEnd(string html, int start)
    {
        var depth = 1;
        var i = start;
        while (i < html.Length)
        {
            var open = html.IndexOf("{{", i, StringComparison.Ordinal);
            if (open < 0) return (-1, html.Length);
            var close = html.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0) return (-1, html.Length);
            var expr = html[(open + 2)..close].Trim();
            i = close + 2;
            if (expr.StartsWith("for ", StringComparison.OrdinalIgnoreCase)) depth++;
            else if (expr.Equals("end", StringComparison.OrdinalIgnoreCase))
            {
                depth--;
                if (depth == 0) return (open, i);
            }
        }

        return (-1, html.Length);
    }

    private static object? Resolve(Dictionary<string, object?> model, string path)
    {
        object? current = model;
        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (current is Dictionary<string, object?> dict)
            {
                if (!dict.TryGetValue(part, out current) &&
                    !dict.TryGetValue(part.ToLowerInvariant(), out current))
                {
                    return null;
                }
            }
            else
            {
                return null;
            }
        }

        return current;
    }

    private static string Format(object? value) => value switch
    {
        null => "",
        JsonElement el when el.ValueKind == JsonValueKind.String => el.GetString() ?? "",
        _ => Convert.ToString(value) ?? "",
    };

    private static void InjectQr(Dictionary<string, object?> model)
    {
        if (model.ContainsKey("qr_src")) return;
        var payload = FirstString(model, "qr") ?? FirstString(model, "serial") ?? FirstString(model, "code");
        if (string.IsNullOrWhiteSpace(payload)) return;
        model["qr_src"] = QrImage.ToPngDataUri(payload);
        model.TryAdd("qr", payload);
    }

    private static string? FirstString(Dictionary<string, object?> model, string key)
    {
        if (!model.TryGetValue(key, out var value) || value is null) return null;
        var text = Convert.ToString(value);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static object? ToObject(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject()
            .ToDictionary(p => p.Name, p => ToObject(p.Value), StringComparer.OrdinalIgnoreCase),
        JsonValueKind.Array => element.EnumerateArray().Select(ToObject).ToList(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number when element.TryGetInt64(out var l) => l,
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };
}
