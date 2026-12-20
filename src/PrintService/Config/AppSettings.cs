using System.Text.Json;
using System.Text.Json.Serialization;
using PrintService.Gateway;

namespace PrintService.Config;

public sealed class NamedPrinter
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "label";
    public string WindowsPrinter { get; set; } = "";
    public int Dpi { get; set; }
    public bool Enabled { get; set; } = true;

    public NamedPrinter Clone() => new()
    {
        Id = Id,
        Name = Name,
        Kind = Kind,
        WindowsPrinter = WindowsPrinter,
        Dpi = Dpi,
        Enabled = Enabled,
    };

    public StationPrinter ToProtocol() => new()
    {
        Name = Name.Trim(),
        Kind = NormalizeKind(Kind),
        Enabled = Enabled,
    };

    public static bool IsValidKind(string? kind)
    {
        var normalized = NormalizeKind(kind);
        return normalized is "label" or "receipt" or "invoice";
    }

    public static string NormalizeKind(string? kind) => (kind ?? "").Trim().ToLowerInvariant();

    public static string KindTitle(string? kind) => NormalizeKind(kind) switch
    {
        "label" => "Label",
        "receipt" => "Receipt",
        "invoice" => "Invoice",
        _ => kind?.Trim() ?? "",
    };
}

public sealed class NamedPrinterListConverter : JsonConverter<List<NamedPrinter>>
{
    public override List<NamedPrinter> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            var list = new List<NamedPrinter>();
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray) break;
                var printer = JsonSerializer.Deserialize<NamedPrinter>(ref reader, options);
                if (printer is not null) list.Add(printer);
            }
            return list;
        }

        if (reader.TokenType == JsonTokenType.StartObject)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            return FromLegacyMap(doc.RootElement);
        }

        reader.Skip();
        return [];
    }

    public override void Write(Utf8JsonWriter writer, List<NamedPrinter> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var printer in value ?? [])
        {
            JsonSerializer.Serialize(writer, printer, options);
        }
        writer.WriteEndArray();
    }

    private static List<NamedPrinter> FromLegacyMap(JsonElement obj)
    {
        var list = new List<NamedPrinter>();
        foreach (var kind in new[] { "label", "receipt", "invoice" })
        {
            var windows = ReadMapValue(obj, kind);
            if (string.IsNullOrWhiteSpace(windows)) continue;
            list.Add(new NamedPrinter
            {
                Name = NamedPrinter.KindTitle(kind),
                Kind = kind,
                WindowsPrinter = windows.Trim(),
                Enabled = true,
            });
        }
        return list;
    }

    private static string? ReadMapValue(JsonElement obj, string kind)
    {
        foreach (var property in obj.EnumerateObject())
        {
            if (!string.Equals(property.Name, kind, StringComparison.OrdinalIgnoreCase)) continue;
            return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
        }
        return null;
    }
}

public sealed class BarTenderSettings
{
    public bool Enabled { get; set; }
    public string DocumentsFolder { get; set; } = "";
    public string DefaultDocument { get; set; } = "";

    public BarTenderSettings Clone() => new()
    {
        Enabled = Enabled,
        DocumentsFolder = DocumentsFolder,
        DefaultDocument = DefaultDocument,
    };
}

public sealed class AppSettings
{
    public string ServerUrl { get; set; } = "ws://127.0.0.1:3000/print-gateway/ws";
    public string Token { get; set; } = "dev-token";
    public string StationId { get; set; } = "";
    public string StationName { get; set; } = "";
    public string LocationId { get; set; } = "";
    public bool StartWithWindows { get; set; } = true;
    public bool PreviewOnly { get; set; }
    public string PreviewFolder { get; set; } = "";
    public bool UseTemplatePaperSettings { get; set; }
    public BarTenderSettings BarTender { get; set; } = new();

    [JsonConverter(typeof(NamedPrinterListConverter))]
    public List<NamedPrinter> Printers { get; set; } = [];

    public AppSettings Clone() => new()
    {
        ServerUrl = ServerUrl,
        Token = Token,
        StationId = StationId,
        StationName = StationName,
        LocationId = LocationId,
        StartWithWindows = StartWithWindows,
        PreviewOnly = PreviewOnly,
        PreviewFolder = PreviewFolder,
        UseTemplatePaperSettings = UseTemplatePaperSettings,
        BarTender = (BarTender ?? new BarTenderSettings()).Clone(),
        Printers = Printers.Select(printer => printer.Clone()).ToList(),
    };

    public (string Engine, BarTenderInfo? BarTender) EngineInfo(BarTenderInfo? status = null)
    {
        if (BarTender is not { Enabled: true })
        {
            return ("html", null);
        }

        return ("bartender", status ?? new BarTenderInfo());
    }

    public List<StationPrinter> ProtocolPrinters()
        => Printers.Select(printer => printer.ToProtocol()).ToList();

    public NamedPrinter ResolveForJob(string? printerName, string? kind)
    {
        if (string.IsNullOrWhiteSpace(printerName))
        {
            throw new InvalidOperationException("Print job is missing a printer name.");
        }

        var name = printerName.Trim();
        var printer = Printers.FirstOrDefault(item =>
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (printer is null)
        {
            throw new InvalidOperationException($"Printer '{name}' is not configured.");
        }

        if (!printer.Enabled)
        {
            throw new InvalidOperationException($"Printer '{printer.Name}' is disabled.");
        }

        var wantKind = NamedPrinter.NormalizeKind(kind);
        if (!string.IsNullOrWhiteSpace(wantKind)
            && !string.Equals(printer.Kind, wantKind, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Printer '{printer.Name}' is type '{printer.Kind}', not '{wantKind}'.");
        }

        if (string.IsNullOrWhiteSpace(printer.WindowsPrinter))
        {
            throw new InvalidOperationException($"Printer '{printer.Name}' has no Windows printer assigned.");
        }

        return printer;
    }
}
