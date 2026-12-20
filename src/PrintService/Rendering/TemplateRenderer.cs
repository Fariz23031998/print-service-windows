using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PrintService.Rendering;

public static partial class TemplateRenderer
{
    private const string DefaultDatePattern = "DD.MM.YYYY";

    public static string Render(string html, JsonElement data)
    {
        var model = ToModel(data);
        var source = NormalizeStashes(html);
        InjectCodes(model, source);
        return RenderBlock(source, model, escape: true);
    }

    /// <summary>Render a template as plain text (no HTML escaping), e.g. for BarTender data sources.</summary>
    public static string RenderText(string template, JsonElement data)
    {
        var model = ToModel(data);
        var source = NormalizeStashes(template);
        InjectCodes(model, source);
        return RenderBlock(source, model, escape: false);
    }

    public static string ResolveHtml(string? renderedHtml, string templateHtml, JsonElement data)
    {
        if (!string.IsNullOrWhiteSpace(renderedHtml))
        {
            return InjectCodePlaceholders(renderedHtml, data);
        }

        return Render(templateHtml, data);
    }

    /// <summary>Fill only {{ barcode_src }} / {{ qr_src }} left in caller-rendered markup.</summary>
    private static string InjectCodePlaceholders(string html, JsonElement data)
    {
        if (!html.Contains("barcode_src", StringComparison.Ordinal) &&
            !html.Contains("qr_src", StringComparison.Ordinal))
        {
            return html;
        }

        Dictionary<string, object?>? model = null;
        return CodePlaceholderRegex().Replace(html, match =>
        {
            model ??= ToModel(data);
            var key = match.Groups[1].Value.ToLowerInvariant();
            InjectCodes(model, key);
            return Escape(FirstString(model, key) ?? "");
        });
    }

    private static Dictionary<string, object?> ToModel(JsonElement data)
        => ToObject(data) as Dictionary<string, object?>
            ?? new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

    // Triple-stash and {{& }} would insert product text as raw HTML; force escaped output.
    private static string NormalizeStashes(string html)
        => html.Replace("{{{", "{{", StringComparison.Ordinal)
            .Replace("}}}", "}}", StringComparison.Ordinal)
            .Replace("{{&", "{{", StringComparison.Ordinal);

    private static string RenderBlock(string html, Dictionary<string, object?> model, bool escape)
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
                        output.Append(RenderBlock(inner, child, escape));
                    }
                }

                i = end.after;
                continue;
            }

            if (expr.Equals("end", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = Evaluate(expr, model);
            output.Append(escape ? Escape(value) : value);
        }

        return output.ToString();
    }

    private static string Evaluate(string expr, Dictionary<string, object?> model)
    {
        if (expr.Length == 0 || expr[0] is '!' or '#' or '/' or '>' or '^')
        {
            return "";
        }

        var tokens = Tokenize(expr);
        if (tokens.Count == 0) return "";
        if (tokens.Count == 1 && !tokens[0].Quoted)
        {
            return Format(Resolve(model, tokens[0].Text));
        }

        var args = tokens.Skip(1).Select(token => ArgValue(token, model)).ToList();
        return tokens[0].Text switch
        {
            "formatNumber" => FormatNumber(args.ElementAtOrDefault(0), args.ElementAtOrDefault(1)),
            "numberPart" => NumberPart(args.ElementAtOrDefault(0), args.ElementAtOrDefault(1), args.Count > 2, args.ElementAtOrDefault(2)),
            "formatDate" => FormatDate(args.ElementAtOrDefault(0), args.Count > 1 ? args[1] : null),
            // Logos are expanded server-side before templates are cached; drop leftovers.
            _ => "",
        };
    }

    private readonly record struct Token(string Text, bool Quoted);

    private static List<Token> Tokenize(string expr)
    {
        var tokens = new List<Token>();
        foreach (Match match in TokenRegex().Matches(expr))
        {
            if (match.Groups[1].Success) tokens.Add(new Token(match.Groups[1].Value, true));
            else if (match.Groups[2].Success) tokens.Add(new Token(match.Groups[2].Value, true));
            else tokens.Add(new Token(match.Groups[3].Value, false));
        }
        return tokens;
    }

    private static object? ArgValue(Token token, Dictionary<string, object?> model)
    {
        if (token.Quoted) return token.Text;
        if (double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return number;
        }
        return token.Text switch
        {
            "true" => true,
            "false" => false,
            "null" or "undefined" => null,
            _ => Resolve(model, token.Text),
        };
    }

    internal static string FormatNumber(object? value, object? pattern = null)
    {
        var amount = ToFiniteNumber(value);
        if (amount is null) return "";
        if (pattern is string text && NumberPattern.TryParse(text, out var parsed))
        {
            return parsed.Format(amount.Value);
        }
        var rounded = Math.Floor(amount.Value * 100 + 0.5) / 100;
        var absFixed = Math.Abs(rounded).ToString("F2", CultureInfo.InvariantCulture);
        var dot = absFixed.IndexOf('.');
        var intPart = absFixed[..dot];
        var decPart = absFixed[(dot + 1)..];
        var grouped = new StringBuilder();
        for (var i = 0; i < intPart.Length; i++)
        {
            if (i > 0 && (intPart.Length - i) % 3 == 0) grouped.Append(' ');
            grouped.Append(intPart[i]);
        }
        var sign = rounded < 0 ? "-" : "";
        return decPart == "00" ? $"{sign}{grouped}" : $"{sign}{grouped}.{decPart}";
    }

    internal static string NumberPart(object? value, object? start, bool hasEnd, object? end)
    {
        var amount = ToFiniteNumber(value);
        if (amount is null) return "";
        var digits = Math.Truncate(Math.Abs(amount.Value)).ToString("0", CultureInfo.InvariantCulture);
        var startIndex = ToIndex(start);
        if (startIndex is null) return "";
        if (!hasEnd) return Slice(digits, startIndex.Value, digits.Length);
        var endIndex = ToIndex(end);
        return endIndex is null ? "" : Slice(digits, startIndex.Value, endIndex.Value);
    }

    internal static string FormatDate(object? value, object? pattern)
    {
        var parts = ParseLabelDate(value);
        if (parts is null) return "";
        var patternText = pattern is string text && !string.IsNullOrWhiteSpace(text)
            ? text.Trim()
            : DefaultDatePattern;
        var (year, month, day) = parts.Value;
        return patternText
            .Replace("YYYY", year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("DD", day.ToString("00", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("MM", month.ToString("00", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("D", day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("M", month.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private static (int year, int month, int day)? ParseLabelDate(object? value)
    {
        if (value is long epochMs) return FromEpochMs(epochMs);
        if (value is double ms) return double.IsFinite(ms) ? FromEpochMs((long)ms) : null;
        if (value is not string raw) return null;

        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return null;

        var slash = SlashDateRegex().Match(trimmed);
        if (slash.Success)
        {
            return Ymd(Int(slash.Groups[3]), Int(slash.Groups[1]), Int(slash.Groups[2]));
        }

        var dotted = DottedDateRegex().Match(trimmed);
        if (dotted.Success)
        {
            return Ymd(Int(dotted.Groups[3]), Int(dotted.Groups[2]), Int(dotted.Groups[1]));
        }

        var iso = IsoDateRegex().Match(trimmed);
        if (iso.Success)
        {
            return Ymd(Int(iso.Groups[1]), Int(iso.Groups[2]), Int(iso.Groups[3]));
        }

        return DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed)
            ? FromDateTime(parsed)
            : null;

        static int Int(Group group) => int.Parse(group.Value, CultureInfo.InvariantCulture);
    }

    private static (int, int, int) FromDateTime(DateTime value) => (value.Year, value.Month, value.Day);

    private static (int, int, int)? FromEpochMs(long ms)
    {
        try
        {
            return FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static (int, int, int)? Ymd(int year, int month, int day)
    {
        if (year < 1 || year > 9999 || month < 1 || month > 12 || day < 1) return null;
        return day <= DateTime.DaysInMonth(year, month) ? (year, month, day) : null;
    }

    private static string Slice(string text, int start, int end)
    {
        var length = text.Length;
        var from = start < 0 ? Math.Max(length + start, 0) : Math.Min(start, length);
        var to = end < 0 ? Math.Max(length + end, 0) : Math.Min(end, length);
        return to > from ? text[from..to] : "";
    }

    private static double? ToFiniteNumber(object? value)
    {
        switch (value)
        {
            case long l:
                return l;
            case double d:
                return double.IsFinite(d) ? d : null;
            case string s:
                var trimmed = s.Trim();
                if (trimmed.Length == 0) return null;
                return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    && double.IsFinite(parsed)
                    ? parsed
                    : null;
            default:
                return null;
        }
    }

    private static int? ToIndex(object? value)
    {
        switch (value)
        {
            case long l:
                return (int)Math.Clamp(l, int.MinValue, int.MaxValue);
            case double d when double.IsFinite(d):
                return (int)Math.Clamp(Math.Truncate(d), int.MinValue, int.MaxValue);
            case string s when !string.IsNullOrWhiteSpace(s):
                return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    && double.IsFinite(parsed)
                    ? (int)Math.Clamp(Math.Truncate(parsed), int.MinValue, int.MaxValue)
                    : null;
            default:
                return null;
        }
    }

    internal static string Escape(string text)
    {
        if (text.Length == 0) return text;
        var isImageUrl = text.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '&' when !isImageUrl: sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&#x27;"); break;
                default: sb.Append(ch); break;
            }
        }
        return sb.ToString();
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
        string s => s,
        bool b => b ? "true" : "false",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };

    /// <summary>Generate barcode/QR data URIs only when the markup uses them and data lacks them.</summary>
    private static void InjectCodes(Dictionary<string, object?> model, string html)
    {
        if (html.Contains("barcode_src", StringComparison.Ordinal) && FirstString(model, "barcode_src") is null)
        {
            var payload = FirstString(model, "barcode") ?? FirstString(model, "code")
                ?? FirstString(model, "sku") ?? FirstString(model, "serial");
            if (payload is not null) model["barcode_src"] = BarcodeImage.ToPngDataUri(payload);
        }

        if (html.Contains("qr_src", StringComparison.Ordinal) && FirstString(model, "qr_src") is null)
        {
            var payload = FirstString(model, "qr") ?? FirstString(model, "barcode")
                ?? FirstString(model, "serial") ?? FirstString(model, "code");
            if (payload is not null)
            {
                model["qr_src"] = QrImage.ToPngDataUri(payload);
                model.TryAdd("qr", payload);
            }
        }
    }

    private static string? FirstString(Dictionary<string, object?> model, string key)
    {
        if (!model.TryGetValue(key, out var value) || value is null) return null;
        var text = Format(value);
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

    [GeneratedRegex("\\{\\{\\{?&?\\s*(barcode_src|qr_src)\\s*\\}?\\}\\}", RegexOptions.IgnoreCase)]
    private static partial Regex CodePlaceholderRegex();

    [GeneratedRegex("\"([^\"]*)\"|'([^']*)'|(\\S+)")]
    private static partial Regex TokenRegex();

    [GeneratedRegex("^(\\d{1,2})/(\\d{1,2})/(\\d{4})$")]
    private static partial Regex SlashDateRegex();

    [GeneratedRegex("^(\\d{1,2})\\.(\\d{1,2})\\.(\\d{4})$")]
    private static partial Regex DottedDateRegex();

    [GeneratedRegex("^(\\d{4})-(\\d{2})-(\\d{2})")]
    private static partial Regex IsoDateRegex();
}
