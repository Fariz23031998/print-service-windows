using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrintService.BarTender;

public sealed class BarTenderEngine : IBarTenderEngine
{
    private const string ResponsePrefix = "@@BT@@";
    private const string HostExeName = "PrintService.BarTender.Host.exe";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string? _customHostPath;
    private Process? _process;
    private bool _disposed;

    public BarTenderEngine(string? customHostPath = null)
    {
        _customHostPath = customHostPath;
    }

    public async Task<BarTenderInspection> InspectAsync(
        string? documentsFolder,
        CancellationToken cancellationToken = default)
    {
        var response = await SendRequestAsync(
            new HostRequest
            {
                Id = Guid.NewGuid().ToString("N"),
                Op = "inspect",
                Folder = string.IsNullOrWhiteSpace(documentsFolder) ? null : documentsFolder.Trim(),
            },
            cancellationToken);

        var docs = (response.Documents ?? [])
            .Where(d => !string.IsNullOrWhiteSpace(d.Name))
            .Select(d => new BarTenderDocumentDescriptor(d.Name.Trim(), d.DataSources ?? []))
            .ToList();

        return new BarTenderInspection(response.Version ?? "", docs);
    }

    public async Task<IReadOnlyDictionary<string, string>> GetExpressionsAsync(
        string documentPath,
        CancellationToken cancellationToken = default)
    {
        var response = await SendRequestAsync(
            new HostRequest
            {
                Id = Guid.NewGuid().ToString("N"),
                Op = "expressions",
                DocumentPath = documentPath,
            },
            cancellationToken);

        return new Dictionary<string, string>(
            response.Expressions ?? new Dictionary<string, string>(),
            StringComparer.OrdinalIgnoreCase);
    }

    public async Task PrintAsync(
        string documentPath,
        string windowsPrinter,
        int copies,
        IReadOnlyDictionary<string, string> values,
        CancellationToken cancellationToken = default)
    {
        await SendRequestAsync(
            new HostRequest
            {
                Id = Guid.NewGuid().ToString("N"),
                Op = "print",
                DocumentPath = documentPath,
                WindowsPrinter = windowsPrinter,
                Copies = Math.Max(1, copies),
                Values = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase),
            },
            cancellationToken);
    }

    public async Task ExportPreviewAsync(
        string documentPath,
        string outputPngPath,
        int dpi,
        IReadOnlyDictionary<string, string> values,
        CancellationToken cancellationToken = default)
    {
        await SendRequestAsync(
            new HostRequest
            {
                Id = Guid.NewGuid().ToString("N"),
                Op = "preview",
                DocumentPath = documentPath,
                OutputPath = outputPngPath,
                Dpi = dpi > 0 ? dpi : 203,
                Values = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase),
            },
            cancellationToken);
    }

    private async Task<HostResponse> SendRequestAsync(
        HostRequest request,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var process = EnsureProcessStarted();
            var line = JsonSerializer.Serialize(request, JsonOptions);
            await process.StandardInput.WriteLineAsync(line.AsMemory(), cancellationToken);
            await process.StandardInput.FlushAsync(cancellationToken);

            while (true)
            {
                var raw = await process.StandardOutput.ReadLineAsync(cancellationToken);
                if (raw is null)
                {
                    var stderr = await ReadPendingErrorAsync(process);
                    DisposeProcess();
                    throw new InvalidOperationException(
                        string.IsNullOrWhiteSpace(stderr)
                            ? "BarTender host process exited unexpectedly. Verify BarTender (Automation edition) is installed."
                            : $"BarTender host exited: {stderr.Trim()}");
                }

                if (!raw.StartsWith(ResponsePrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                var payloadJson = raw.Substring(ResponsePrefix.Length);
                var response = JsonSerializer.Deserialize<HostResponse>(payloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("Invalid response from BarTender host.");

                if (!string.Equals(response.Id, request.Id, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!response.Ok)
                {
                    throw new InvalidOperationException(
                        string.IsNullOrWhiteSpace(response.Error)
                            ? "BarTender not installed or not Automation edition."
                            : response.Error);
                }

                return response;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private Process EnsureProcessStarted()
    {
        if (_process is { HasExited: false })
        {
            return _process;
        }

        DisposeProcess();

        var hostPath = ResolveHostExecutablePath();
        if (!File.Exists(hostPath))
        {
            throw new FileNotFoundException(
                $"BarTender helper executable was not found at '{hostPath}'.",
                hostPath);
        }

        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var startInfo = new ProcessStartInfo
        {
            FileName = hostPath,
            WorkingDirectory = Path.GetDirectoryName(hostPath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8NoBom,
            StandardOutputEncoding = utf8NoBom,
            StandardErrorEncoding = utf8NoBom,
        };

        var proc = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start BarTender helper process.");
        _process = proc;
        return proc;
    }

    private string ResolveHostExecutablePath()
    {
        if (!string.IsNullOrWhiteSpace(_customHostPath))
        {
            return _customHostPath;
        }

        var beside = Path.Combine(AppContext.BaseDirectory, HostExeName);
        if (File.Exists(beside))
        {
            return beside;
        }

        return beside;
    }

    private static async Task<string> ReadPendingErrorAsync(Process process)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            return await process.StandardError.ReadToEndAsync(cts.Token);
        }
        catch
        {
            return "";
        }
    }

    private void DisposeProcess()
    {
        if (_process is null) return;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
        finally
        {
            _process.Dispose();
            _process = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        await _gate.WaitAsync();
        try
        {
            if (_process is { HasExited: false })
            {
                try
                {
                    var req = JsonSerializer.Serialize(new HostRequest { Id = "bye", Op = "shutdown" }, JsonOptions);
                    await _process.StandardInput.WriteLineAsync(req);
                    await _process.StandardInput.FlushAsync();
                    _process.StandardInput.Close();
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await _process.WaitForExitAsync(cts.Token);
                }
                catch
                {
                    // Fall through to DisposeProcess
                }
            }

            DisposeProcess();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private sealed class HostRequest
    {
        public string Id { get; set; } = "";
        public string Op { get; set; } = "";
        public string? Folder { get; set; }
        public string? DocumentPath { get; set; }
        public string? WindowsPrinter { get; set; }
        public string? OutputPath { get; set; }
        public int? Copies { get; set; }
        public int? Dpi { get; set; }
        public Dictionary<string, string>? Values { get; set; }
    }

    private sealed class HostResponse
    {
        public string Id { get; set; } = "";
        public bool Ok { get; set; }
        public string? Error { get; set; }
        public string? Version { get; set; }
        public List<HostDoc>? Documents { get; set; }
        public Dictionary<string, string>? Expressions { get; set; }
    }

    private sealed class HostDoc
    {
        public string Name { get; set; } = "";
        public List<string>? DataSources { get; set; }
    }
}
