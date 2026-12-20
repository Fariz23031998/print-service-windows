using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using PrintService.BarTender;
using PrintService.Config;

namespace PrintService.Gateway;

public sealed class PrintGatewayClient : IDisposable
{
    private readonly SettingsStore _settings;
    private readonly IBarTenderEngine? _barTender;
    private readonly object _sendGate = new();
    private readonly object _watcherGate = new();
    private CancellationTokenSource? _loopCts;
    private ClientWebSocket? _socket;
    private Task? _loop;
    private FileSystemWatcher? _docWatcher;
    private CancellationTokenSource? _watcherDebounceCts;
    private string? _watchedFolder;
    private int _reconnectDelayMs = 1000;

    public GatewayStatus Status { get; private set; } = GatewayStatus.Offline;
    public string StatusText { get; private set; } = "Offline";

    public event Action<GatewayStatus, string>? StatusChanged;
    public event Action<IReadOnlyList<PrintTemplate>, IReadOnlyList<PrintJob>>? HelloReceived;
    public event Action<IReadOnlyList<PrintTemplate>>? TemplatesReceived;
    public event Action<PrintJob>? PrintReceived;

    public PrintGatewayClient(SettingsStore settings, IBarTenderEngine? barTender = null)
    {
        _settings = settings;
        _barTender = barTender;
    }

    public void Start()
    {
        Stop();
        RefreshDocumentWatcher();
        _loopCts = new CancellationTokenSource();
        _loop = Task.Run(() => RunLoopAsync(_loopCts.Token));
    }

    public void Stop()
    {
        DisposeWatcher();
        try
        {
            _loopCts?.Cancel();
            _socket?.Abort();
        }
        catch
        {
            // ignore
        }
        _loopCts?.Dispose();
        _loopCts = null;
        SetStatus(GatewayStatus.Offline, "Offline");
    }

    public void Reconnect()
    {
        _reconnectDelayMs = 500;
        Start();
    }

    public async Task SendResultAsync(string jobId, bool ok, string? error)
    {
        await SendAsync(new Envelope
        {
            Type = "result",
            JobId = jobId,
            Ok = ok,
            Error = error,
        });
    }

    public async Task SendPrintersAsync(CancellationToken cancellationToken = default)
    {
        var settings = _settings.Current;
        var (engine, barTender) = await ResolveEngineInfoAsync(settings, cancellationToken);
        await SendAsync(new Envelope
        {
            Type = "printers",
            AgentVersion = AppVersion.Version,
            Engine = engine,
            BarTender = barTender,
            Printers = settings.ProtocolPrinters(),
        });
    }

    public void RefreshDocumentWatcher()
    {
        var bt = _settings.Current.BarTender;
        var folder = bt is { Enabled: true } && !string.IsNullOrWhiteSpace(bt.DocumentsFolder)
            ? bt.DocumentsFolder.Trim()
            : null;

        lock (_watcherGate)
        {
            if (string.Equals(_watchedFolder, folder, StringComparison.OrdinalIgnoreCase)
                && (_docWatcher is not null || folder is null))
            {
                return;
            }

            DisposeWatcherUnsafe();

            if (folder is null || !Directory.Exists(folder))
            {
                return;
            }

            try
            {
                var watcher = new FileSystemWatcher(folder, "*.btw")
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                };
                watcher.Created += OnDocumentsChanged;
                watcher.Deleted += OnDocumentsChanged;
                watcher.Renamed += OnDocumentsChanged;
                watcher.Changed += OnDocumentsChanged;
                watcher.EnableRaisingEvents = true;
                _docWatcher = watcher;
                _watchedFolder = folder;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not watch BarTender documents folder '{folder}': {ex.Message}");
            }
        }
    }

    private void OnDocumentsChanged(object sender, FileSystemEventArgs e)
    {
        CancellationTokenSource cts;
        lock (_watcherGate)
        {
            _watcherDebounceCts?.Cancel();
            _watcherDebounceCts?.Dispose();
            _watcherDebounceCts = new CancellationTokenSource();
            cts = _watcherDebounceCts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, cts.Token);
                if (Status == GatewayStatus.Connected)
                {
                    await SendPrintersAsync(cts.Token);
                }
            }
            catch (OperationCanceledException)
            {
                // superseded by newer file event
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Failed to push updated BarTender documents: {ex.Message}");
            }
        });
    }

    private async Task<(string Engine, BarTenderInfo? BarTender)> ResolveEngineInfoAsync(
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        if (settings.BarTender is not { Enabled: true })
        {
            return settings.EngineInfo();
        }

        var folder = settings.BarTender.DocumentsFolder;
        if (_barTender is not null)
        {
            try
            {
                var inspected = await _barTender.InspectAsync(folder, cancellationToken);
                return settings.EngineInfo(new BarTenderInfo
                {
                    Version = string.IsNullOrWhiteSpace(inspected.Version) ? null : inspected.Version,
                    Documents = inspected.Documents
                        .Select(doc => new BarTenderDocument
                        {
                            Name = doc.Name,
                            DataSources = doc.DataSources.ToList(),
                        })
                        .ToList(),
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"BarTender inspection failed; falling back to directory scan: {ex.Message}");
            }
        }

        return settings.EngineInfo(FallbackScanDocuments(folder));
    }

    private static BarTenderInfo FallbackScanDocuments(string? folder)
    {
        var info = new BarTenderInfo();
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return info;
        }

        try
        {
            info.Documents = Directory.GetFiles(folder.Trim(), "*.btw", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Select(name => new BarTenderDocument { Name = name!, DataSources = [] })
                .ToList();
        }
        catch
        {
            // ignore folder scan errors
        }
        return info;
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                SetStatus(
                    Status is GatewayStatus.Offline or GatewayStatus.AuthFailed
                        ? GatewayStatus.Connecting
                        : GatewayStatus.Reconnecting,
                    Status is GatewayStatus.Offline or GatewayStatus.AuthFailed ? "Connecting" : "Reconnecting");
                await ConnectOnceAsync(cancellationToken);
                _reconnectDelayMs = 1000;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Gateway disconnected ({_settings.Current.ServerUrl}): {ex.Message}");
                SetStatus(GatewayStatus.Reconnecting, "Reconnecting");
            }

            if (cancellationToken.IsCancellationRequested) break;
            try
            {
                await Task.Delay(_reconnectDelayMs, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            _reconnectDelayMs = Math.Min(_reconnectDelayMs * 2, 30_000);
        }
    }

    private async Task ConnectOnceAsync(CancellationToken cancellationToken)
    {
        var settings = _settings.Current;
        if (!Uri.TryCreate(settings.ServerUrl, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("Server URL is invalid.");
        }

        var (engine, barTender) = await ResolveEngineInfoAsync(settings, cancellationToken);

        var socket = new ClientWebSocket();
        _socket = socket;
        await socket.ConnectAsync(uri, cancellationToken);
        await SendAsync(new Envelope
        {
            Type = "auth",
            Token = settings.Token,
            StationId = settings.StationId,
            StationName = settings.StationName,
            LocationId = string.IsNullOrWhiteSpace(settings.LocationId) ? null : settings.LocationId,
            AgentVersion = AppVersion.Version,
            Engine = engine,
            BarTender = barTender,
            Printers = settings.ProtocolPrinters(),
        });

        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            var raw = await ReceiveTextAsync(socket, cancellationToken);
            if (raw is null) break;
            Envelope? message;
            try
            {
                message = JsonSerializer.Deserialize<Envelope>(raw, ProtocolJson.Options);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Bad gateway JSON: {ex.Message}");
                continue;
            }

            if (message is null || string.IsNullOrWhiteSpace(message.Type)) continue;
            HandleMessage(message);
        }
    }

    private void HandleMessage(Envelope message)
    {
        switch (message.Type)
        {
            case "hello":
                SetStatus(GatewayStatus.Connected, "Connected");
                HelloReceived?.Invoke(message.Templates ?? [], message.Jobs ?? []);
                break;
            case "templates":
                TemplatesReceived?.Invoke(message.Templates ?? []);
                break;
            case "print":
                if (message.Job is not null)
                {
                    PrintReceived?.Invoke(message.Job);
                }
                break;
            case "ping":
                _ = SendAsync(new Envelope { Type = "pong" });
                break;
            case "auth_failed":
            case "error":
                var text = message.Message ?? message.Type;
                AppLog.Warn($"Gateway: {text}");
                if (message.Type == "auth_failed")
                {
                    SetStatus(GatewayStatus.AuthFailed, "Auth failed");
                }
                break;
        }
    }

    private async Task SendAsync(Envelope payload)
    {
        var socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open) return;
        var json = JsonSerializer.Serialize(payload, ProtocolJson.Options);
        var bytes = Encoding.UTF8.GetBytes(json);
        Task send;
        lock (_sendGate)
        {
            send = socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        await send;
    }

    private static async Task<string?> ReceiveTextAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        using var stream = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
                return null;
            }
            stream.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }
    }

    private void SetStatus(GatewayStatus status, string text)
    {
        Status = status;
        StatusText = text;
        StatusChanged?.Invoke(status, text);
    }

    private void DisposeWatcher()
    {
        lock (_watcherGate)
        {
            DisposeWatcherUnsafe();
        }
    }

    private void DisposeWatcherUnsafe()
    {
        try
        {
            _watcherDebounceCts?.Cancel();
            _watcherDebounceCts?.Dispose();
        }
        catch
        {
            // ignore
        }
        _watcherDebounceCts = null;

        try
        {
            if (_docWatcher is not null)
            {
                _docWatcher.EnableRaisingEvents = false;
                _docWatcher.Dispose();
            }
        }
        catch
        {
            // ignore
        }
        _docWatcher = null;
        _watchedFolder = null;
    }

    public void Dispose() => Stop();
}
