using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrintService.Gateway;

public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

public sealed class PaperSizeMm
{
    public double WidthMm { get; set; }
    public double HeightMm { get; set; }
    public string Orientation { get; set; } = "portrait";
}

public sealed class PrintTemplate
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public int Version { get; set; }
    public PaperSizeMm Paper { get; set; } = new();
    public string Html { get; set; } = "";
}

public sealed class StationPrinter
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class BarTenderDocument
{
    public string Name { get; set; } = "";
    public List<string> DataSources { get; set; } = [];
}

public sealed class BarTenderInfo
{
    public string? Version { get; set; }
    public List<BarTenderDocument> Documents { get; set; } = [];
}

public sealed class PrintJob
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string PrinterName { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public int Copies { get; set; } = 1;
    public JsonElement Data { get; set; }
    public string? Html { get; set; }
    public string? Engine { get; set; }
    public string? Document { get; set; }
}

public sealed class Envelope
{
    public string Type { get; set; } = "";
    public string? Token { get; set; }
    public string? StationId { get; set; }
    public string? StationName { get; set; }
    public string? LocationId { get; set; }
    public string? AgentVersion { get; set; }
    public string? Engine { get; set; }
    [JsonPropertyName("bartender")]
    public BarTenderInfo? BarTender { get; set; }
    public string? JobId { get; set; }
    public bool? Ok { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public PrintJob? Job { get; set; }
    public List<PrintTemplate>? Templates { get; set; }
    public List<PrintJob>? Jobs { get; set; }
    public List<StationPrinter>? Printers { get; set; }
}

public enum GatewayStatus
{
    Offline,
    Connecting,
    Reconnecting,
    Connected,
    AuthFailed,
}
