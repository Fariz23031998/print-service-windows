using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

var token = Environment.GetEnvironmentVariable("PRINT_SAMPLE_TOKEN")?.Trim() is { Length: > 0 } envToken
    ? envToken
    : "dev-token";
var port = int.TryParse(Environment.GetEnvironmentVariable("PRINT_SAMPLE_PORT"), out var parsedPort)
    ? parsedPort
    : 5088;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
app.Urls.Clear();
app.Urls.Add($"http://127.0.0.1:{port}");
app.UseWebSockets();

var json = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
};

var templates = SeedTemplates.All();
var jobs = new ConcurrentDictionary<string, PrintJob>(StringComparer.OrdinalIgnoreCase);
var stations = new ConcurrentDictionary<string, Station>(StringComparer.OrdinalIgnoreCase);

app.MapGet("/", () => Results.Text(
    $"Print Service sample server on :{port}\nPOST /jobs  GET /templates  WS /print-gateway/ws\nToken: {token}\n",
    "text/plain"));

app.MapGet("/templates", () => Results.Json(new { templates }, json));

app.MapPut("/templates", async (HttpRequest request) =>
{
    var body = await JsonSerializer.DeserializeAsync<TemplatesBody>(request.Body, json);
    if (body?.Templates is null || body.Templates.Count == 0)
    {
        return Results.BadRequest(new { message = "templates required" });
    }

    foreach (var template in body.Templates)
    {
        template.Version = Math.Max(1, template.Version) + 0;
        var existing = templates.FindIndex(t => t.Id == template.Id);
        if (existing >= 0)
        {
            template.Version = templates[existing].Version + 1;
            templates[existing] = template;
        }
        else
        {
            template.Version = Math.Max(1, template.Version);
            templates.Add(template);
        }
    }

    await BroadcastAsync(new Envelope { Type = "templates", Templates = templates.ToList() });
    return Results.Json(new { templates }, json);
});

app.MapPost("/jobs", async (HttpRequest request) =>
{
    var body = await JsonSerializer.DeserializeAsync<PrintJob>(request.Body, json);
    if (body is null || string.IsNullOrWhiteSpace(body.Kind))
    {
        return Results.BadRequest(new { message = "kind required" });
    }

    body.Id = string.IsNullOrWhiteSpace(body.Id) ? Guid.NewGuid().ToString("N") : body.Id;
    body.TemplateId = string.IsNullOrWhiteSpace(body.TemplateId) ? body.Kind : body.TemplateId;
    body.Copies = body.Copies < 1 ? 1 : body.Copies;
    body.Status = "pending";
    jobs[body.Id] = body;
    await DeliverAsync(body);
    return Results.Json(new { job = body }, json, statusCode: 201);
});

app.Map("/print-gateway/ws", async context =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = 400;
        return;
    }

    using var ws = await context.WebSockets.AcceptWebSocketAsync();
    var station = new Station { Socket = ws };
    using var authCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    Envelope? first;
    try
    {
        first = await ReceiveAsync(ws, authCts.Token);
    }
    catch
    {
        await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "auth_timeout", CancellationToken.None);
        return;
    }

    if (first?.Type != "auth" || !string.Equals(first.Token, token, StringComparison.Ordinal))
    {
        await SendAsync(ws, new Envelope { Type = "auth_failed", Message = "invalid_token" });
        await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "invalid_token", CancellationToken.None);
        return;
    }

    station.StationId = string.IsNullOrWhiteSpace(first.StationId) ? Guid.NewGuid().ToString("N") : first.StationId;
    station.LocationId = first.LocationId;
    station.AgentVersion = first.AgentVersion;
    station.Engine = NormalizeEngine(first.Engine);
    station.BarTender = first.BarTender;
    station.Printers = first.Printers ?? [];
    stations[station.StationId] = station;
    Console.WriteLine($"Station {station.StationId} connected (agent {station.AgentVersion ?? "unknown"}, engine {station.Engine}).");

    var pending = jobs.Values
        .Where(job => job.Status == "pending" && MatchesJob(station, job))
        .ToList();
    await SendAsync(ws, new Envelope { Type = "hello", Templates = templates.ToList(), Jobs = pending });

    try
    {
        while (ws.State == WebSocketState.Open)
        {
            var message = await ReceiveAsync(ws, CancellationToken.None);
            if (message is null) break;
            if (message.Type == "ping")
            {
                await SendAsync(ws, new Envelope { Type = "pong" });
                continue;
            }

            if (message.Type == "printers")
            {
                station.AgentVersion = message.AgentVersion ?? station.AgentVersion;
                station.Engine = NormalizeEngine(message.Engine);
                station.BarTender = message.BarTender;
                station.Printers = message.Printers ?? [];
                continue;
            }

            if (message.Type == "result" && !string.IsNullOrWhiteSpace(message.JobId) && jobs.TryGetValue(message.JobId, out var job))
            {
                job.Status = message.Ok == true ? "printed" : "failed";
                job.Error = message.Error;
            }
        }
    }
    finally
    {
        stations.TryRemove(station.StationId, out _);
    }
});

Console.WriteLine($"Sample print server http://127.0.0.1:{port}");
Console.WriteLine($"WebSocket ws://127.0.0.1:{port}/print-gateway/ws");
app.Run();

bool MatchesLocation(Station station, PrintJob job)
{
    if (string.IsNullOrWhiteSpace(job.LocationId) || string.IsNullOrWhiteSpace(station.LocationId))
    {
        return true;
    }

    return string.Equals(job.LocationId, station.LocationId, StringComparison.OrdinalIgnoreCase);
}

string NormalizeEngine(string? engine)
    => string.Equals(engine?.Trim(), "bartender", StringComparison.OrdinalIgnoreCase)
        ? "bartender"
        : "html";

bool MatchesJob(Station station, PrintJob job)
{
    return MatchesLocation(station, job) && MatchesPrinter(station, job) && MatchesEngine(station, job);
}

bool MatchesEngine(Station station, PrintJob job)
{
    if (!string.Equals(job.Kind?.Trim(), "label", StringComparison.OrdinalIgnoreCase))
    {
        return true;
    }

    if (string.IsNullOrWhiteSpace(job.Engine))
    {
        return true;
    }

    return string.Equals(station.Engine, NormalizeEngine(job.Engine), StringComparison.OrdinalIgnoreCase);
}

bool MatchesPrinter(Station station, PrintJob job)
{
    if (string.IsNullOrWhiteSpace(job.PrinterName))
    {
        return true;
    }

    return station.Printers.Any(printer =>
        printer.Enabled
        && string.Equals(printer.Name, job.PrinterName, StringComparison.OrdinalIgnoreCase)
        && (string.IsNullOrWhiteSpace(job.Kind)
            || string.Equals(printer.Kind, job.Kind, StringComparison.OrdinalIgnoreCase)));
}

async Task DeliverAsync(PrintJob job)
{
    foreach (var station in stations.Values.ToArray())
    {
        if (station.Socket.State != WebSocketState.Open) continue;
        if (!MatchesJob(station, job)) continue;
        await SendAsync(station.Socket, new Envelope { Type = "print", Job = job });
    }
}

async Task BroadcastAsync(Envelope envelope)
{
    foreach (var station in stations.Values.ToArray())
    {
        if (station.Socket.State == WebSocketState.Open)
        {
            await SendAsync(station.Socket, envelope);
        }
    }
}

async Task SendAsync(WebSocket ws, Envelope envelope)
{
    if (ws.State != WebSocketState.Open) return;
    var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, json));
    await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
}

async Task<Envelope?> ReceiveAsync(WebSocket ws, CancellationToken cancellationToken)
{
    var buffer = new byte[64 * 1024];
    using var stream = new MemoryStream();
    while (true)
    {
        var result = await ws.ReceiveAsync(buffer, cancellationToken);
        if (result.MessageType == WebSocketMessageType.Close) return null;
        stream.Write(buffer, 0, result.Count);
        if (result.EndOfMessage)
        {
            return JsonSerializer.Deserialize<Envelope>(stream.ToArray(), json);
        }
    }
}

sealed class Station
{
    public string StationId { get; set; } = "";
    public string? LocationId { get; set; }
    public string? AgentVersion { get; set; }
    public string Engine { get; set; } = "html";
    public JsonElement? BarTender { get; set; }
    public List<StationPrinter> Printers { get; set; } = [];
    public required WebSocket Socket { get; set; }
}

sealed class StationPrinter
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

sealed class PaperSizeMm
{
    public double WidthMm { get; set; }
    public double HeightMm { get; set; }
    public string Orientation { get; set; } = "portrait";
}

sealed class PrintTemplate
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public int Version { get; set; }
    public PaperSizeMm Paper { get; set; } = new();
    public string Html { get; set; } = "";
}

sealed class PrintJob
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? PrinterName { get; set; }
    public string TemplateId { get; set; } = "";
    public string? Engine { get; set; }
    public string? Document { get; set; }
    public int Copies { get; set; } = 1;
    public string? LocationId { get; set; }
    public JsonElement Data { get; set; }
    public string Status { get; set; } = "pending";
    public string? Error { get; set; }
}

sealed class Envelope
{
    public string Type { get; set; } = "";
    public string? Token { get; set; }
    public string? StationId { get; set; }
    public string? StationName { get; set; }
    public string? LocationId { get; set; }
    public string? AgentVersion { get; set; }
    public string? Engine { get; set; }
    public JsonElement? BarTender { get; set; }
    public string? JobId { get; set; }
    public bool? Ok { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public PrintJob? Job { get; set; }
    public List<PrintTemplate>? Templates { get; set; }
    public List<PrintJob>? Jobs { get; set; }
    public List<StationPrinter>? Printers { get; set; }
}

sealed class TemplatesBody
{
    public List<PrintTemplate>? Templates { get; set; }
}

static class SeedTemplates
{
    public static List<PrintTemplate> All() =>
    [
        new()
        {
            Id = "label",
            Kind = "label",
            Version = 1,
            Paper = new PaperSizeMm { WidthMm = 58, HeightMm = 40 },
            Html = """
                   <!DOCTYPE html><html><head><meta charset="utf-8"/>
                   <style>
                     html,body{margin:0;padding:0;width:58mm;height:40mm;font-family:Arial,sans-serif}
                     .box{display:flex;align-items:center;gap:3mm;padding:2mm;height:36mm;box-sizing:border-box}
                     img{width:28mm;height:28mm}
                     .serial{font-size:12pt;font-weight:700}
                     .name{font-size:9pt;margin-top:1mm}
                   </style></head><body>
                   <div class="box">
                     <img src="{{ qr_src }}" alt="QR"/>
                     <div>
                       <div class="serial">{{ serial }}</div>
                       <div class="name">{{ device_name }}</div>
                     </div>
                   </div></body></html>
                   """,
        },
        new()
        {
            Id = "receipt",
            Kind = "receipt",
            Version = 1,
            Paper = new PaperSizeMm { WidthMm = 80, HeightMm = 200 },
            Html = """
                   <!DOCTYPE html><html><head><meta charset="utf-8"/>
                   <style>
                     html,body{margin:0;padding:4mm;width:72mm;font-family:Arial,sans-serif;font-size:10pt}
                     h1{font-size:13pt;margin:0 0 2mm}
                     table{width:100%;border-collapse:collapse}
                     td{padding:1mm 0}
                     .right{text-align:right}
                     .total{font-weight:700;border-top:1px dashed #000;margin-top:2mm;padding-top:2mm}
                   </style></head><body>
                   <h1>{{ title }}</h1>
                   <div>{{ date }}</div>
                   <table>
                   {{ for line in lines }}
                     <tr><td>{{ line.name }} × {{ line.quantity }}</td><td class="right">{{ line.amount }}</td></tr>
                   {{ end }}
                   </table>
                   <div class="total">Итого: {{ total }}</div>
                   </body></html>
                   """,
        },
        new()
        {
            Id = "invoice",
            Kind = "invoice",
            Version = 1,
            Paper = new PaperSizeMm { WidthMm = 210, HeightMm = 297 },
            Html = """
                   <!DOCTYPE html><html><head><meta charset="utf-8"/>
                   <style>
                     body{font-family:Arial,sans-serif;margin:18mm;font-size:11pt;color:#111}
                     h1{margin:0 0 8px}
                     table{width:100%;border-collapse:collapse;margin-top:12px}
                     th,td{border:1px solid #ccc;padding:6px 8px;text-align:left}
                     th{background:#f2f2f2}
                     .right{text-align:right}
                     .meta{margin:12px 0}
                   </style></head><body>
                   <h1>{{ title }}</h1>
                   <div class="meta">{{ subtitle }}</div>
                   <table>
                     <thead><tr><th>№</th><th>Наименование</th><th>Кол-во</th><th class="right">Сумма</th></tr></thead>
                     <tbody>
                     {{ for line in lines }}
                       <tr><td>{{ line.number }}</td><td>{{ line.name }}</td><td>{{ line.quantity }}</td><td class="right">{{ line.amount }}</td></tr>
                     {{ end }}
                     </tbody>
                   </table>
                   <p><strong>Итого: {{ total }}</strong></p>
                   </body></html>
                   """,
        },
    ];
}
