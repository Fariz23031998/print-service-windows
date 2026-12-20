using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Text.Json;
using PrintService.Config;
using PrintService.Gateway;
using PrintService.Rendering;
using PrintService.Templates;

namespace PrintService.Printing;

public sealed class PrintJobProcessor : IAsyncDisposable
{
    private readonly SettingsStore _settings;
    private readonly TemplateStore _templates;
    private readonly HtmlPrintEngine _engine = new();
    private readonly ConcurrentQueue<PrintJob> _queue = new();
    private readonly JobIdTracker _ids = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly SynchronizationContext _ui;
    private Task? _worker;

    public bool Paused { get; set; }
    public string LastJobSummary { get; private set; } = "No jobs yet.";

    public event Action<PrintJob, bool, string?>? JobFinished;
    public event Action<string>? Progress;

    public PrintJobProcessor(SettingsStore settings, TemplateStore templates, SynchronizationContext ui)
    {
        _settings = settings;
        _templates = templates;
        _ui = ui;
    }

    public void Start()
    {
        _ = Task.Run(() => _engine.WarmUpAsync(_cts.Token));
        _worker = Task.Run(() => LoopAsync(_cts.Token));
    }

    public EnqueueResult Enqueue(PrintJob job)
    {
        if (string.IsNullOrWhiteSpace(job.Id))
        {
            job.Id = Guid.NewGuid().ToString("N");
        }
        var result = _ids.TryBegin(job.Id);
        if (result != EnqueueResult.Queued)
        {
            Progress?.Invoke($"Skipped duplicate {job.Kind} job {job.Id} ({result}).");
            return result;
        }
        _queue.Enqueue(job);
        _signal.Release();
        Progress?.Invoke($"Queued {job.Kind} job {job.Id}.");
        return result;
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(cancellationToken);
                while (Paused)
                {
                    await Task.Delay(250, cancellationToken);
                }

                if (!_queue.TryDequeue(out var job)) continue;
                await ProcessAsync(job, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                AppLog.Error("Print worker failed", ex);
            }
        }
    }

    private async Task ProcessAsync(PrintJob job, CancellationToken cancellationToken)
    {
        try
        {
            var total = Stopwatch.StartNew();
            Progress?.Invoke($"Printing {job.Kind} {job.Id}...");
            var template = _templates.Find(job.TemplateId, job.Kind)
                ?? throw new InvalidOperationException($"No template for kind '{job.Kind}'.");
            var paper = template.Paper ?? new PaperSizeMm();
            if (paper.WidthMm <= 0) paper.WidthMm = DefaultWidth(job.Kind);
            if (paper.HeightMm <= 0) paper.HeightMm = DefaultHeight(job.Kind);

            var settings = _settings.Current;
            NamedPrinter? printer = null;
            int dpi;
            if (!settings.PreviewOnly)
            {
                printer = settings.ResolveForJob(job.PrinterName, job.Kind);
                dpi = WindowsPrinter.GetDpi(printer.WindowsPrinter, printer.Dpi, job.Kind);
            }
            else
            {
                var overrideDpi = FindPreviewDpiOverride(settings, job.PrinterName);
                dpi = overrideDpi > 0 ? overrideDpi : 203;
                AppLog.Info($"Resolved DPI={dpi} ({(overrideDpi > 0 ? "printer override" : "preview default")})");
            }

            var data = job.Data.ValueKind == JsonValueKind.Undefined
                ? JsonDocument.Parse("{}").RootElement
                : job.Data;
            var step = Stopwatch.StartNew();
            var html = TemplateRenderer.ResolveHtml(job.Html, template.Html, data);
            var templateMs = step.ElapsedMilliseconds;
            step.Restart();
            var png = await _engine.RenderPngAsync(html, paper, dpi, cancellationToken);
            var renderMs = step.ElapsedMilliseconds;
            step.Restart();
            using var stream = new MemoryStream(png);
            using var loaded = Image.FromStream(stream);
            using var rendered = new Bitmap(loaded);
            rendered.SetResolution(dpi, dpi);

            var useMonochrome = NamedPrinter.NormalizeKind(job.Kind) is "label" or "receipt";
            using var mono = useMonochrome ? MonochromeConverter.ToMonochrome(rendered) : null;
            var image = mono ?? rendered;
            var monoMs = step.ElapsedMilliseconds;
            step.Restart();

            if (settings.PreviewOnly || !string.IsNullOrWhiteSpace(settings.PreviewFolder))
            {
                var folder = string.IsNullOrWhiteSpace(settings.PreviewFolder)
                    ? Path.Combine(AppPaths.Root, "preview")
                    : settings.PreviewFolder;
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, $"{job.Kind}-{job.Id}.png");
                image.Save(path, ImageFormat.Png);
                AppLog.Info($"Preview saved: {path}");
            }

            if (!settings.PreviewOnly)
            {
                var copies = job.Copies < 1 ? 1 : job.Copies;
                await RunOnUiAsync(() => WindowsPrinter.PrintImage(
                    printer!.WindowsPrinter,
                    image,
                    paper,
                    copies,
                    dpi,
                    settings.UseTemplatePaperSettings));
            }

            var spoolMs = step.ElapsedMilliseconds;
            LastJobSummary = $"{DateTime.Now:HH:mm:ss} printed {job.Kind} {job.Id}";
            AppLog.Info(
                $"{LastJobSummary} (templateMs={templateMs} renderMs={renderMs} monoMs={monoMs} " +
                $"spoolMs={spoolMs} totalMs={total.ElapsedMilliseconds})");
            _ids.Finish(job.Id, printed: true);
            JobFinished?.Invoke(job, true, null);
        }
        catch (Exception ex)
        {
            LastJobSummary = $"{DateTime.Now:HH:mm:ss} failed {job.Kind} {job.Id}: {ex.Message}";
            AppLog.Error($"Job {job.Id} failed", ex);
            _ids.Finish(job.Id, printed: false);
            JobFinished?.Invoke(job, false, ex.Message);
        }
    }

    private Task RunOnUiAsync(Action action)
    {
        var tcs = new TaskCompletionSource();
        _ui.Post(_ =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }, null);
        return tcs.Task;
    }

    private static int FindPreviewDpiOverride(AppSettings settings, string? printerName)
    {
        if (string.IsNullOrWhiteSpace(printerName)) return 0;
        var name = printerName.Trim();
        var printer = settings.Printers.FirstOrDefault(item =>
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        return printer?.Dpi ?? 0;
    }

    private static double DefaultWidth(string kind) => kind.ToLowerInvariant() switch
    {
        "label" => 58,
        "receipt" => 80,
        _ => 210,
    };

    private static double DefaultHeight(string kind) => kind.ToLowerInvariant() switch
    {
        "label" => 40,
        "receipt" => 200,
        _ => 297,
    };

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_worker is not null)
        {
            try { await _worker; } catch { /* ignore */ }
        }
        await _engine.DisposeAsync();
        _cts.Dispose();
        _signal.Dispose();
    }
}
