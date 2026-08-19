using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using PrintService.Config;

namespace PrintService.Gateway;

public sealed class PrintGatewayClient : IDisposable
{
    private readonly SettingsStore _settings;
    private readonly object _sendGate = new();
    private CancellationTokenSource? _loopCts;
    private ClientWebSocket? _socket;
    private Task? _loop;
    private int _reconnectDelayMs = 1000;

    public GatewayStatus Status { get; private set; } = GatewayStatus.Offline;
    public string StatusText { get; private set; } = "Offline";

    public event Action<GatewayStatus, string>? StatusChanged;
    public event Action<IReadOnlyList<PrintTemplate>, IReadOnlyList<PrintJob>>? HelloReceived;
    public event Action<IReadOnlyList<PrintTemplate>>? TemplatesReceived;
    public event Action<PrintJob>? PrintReceived;

    public PrintGatewayClient(SettingsStore settings)
    {
        _settings = settings;
    }

    public void Start()
    {
        Stop();
        _loopCts = new CancellationTokenSource();
        _loop = Task.Run(() => RunLoopAsync(_loopCts.Token));
    }

    public void Stop()
    {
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

    public Task SendPrintersAsync()
        => SendAsync(new Envelope
        {
            Type = "printers",
            Printers = _settings.Current.ProtocolPrinters(),
        });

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

    public void Dispose() => Stop();
}
