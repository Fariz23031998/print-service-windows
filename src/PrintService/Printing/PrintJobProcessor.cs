using System.Collections.Concurrent;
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
        _worker = Task.Run(() => LoopAsync(_cts.Token));
    }

    public void Enqueue(PrintJob job)
    {
        if (string.IsNullOrWhiteSpace(job.Id))
        {
            job.Id = Guid.NewGuid().ToString("N");
        }
        _queue.Enqueue(job);
        _signal.Release();
        Progress?.Invoke($"Queued {job.Kind} job {job.Id}.");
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
            Progress?.Invoke($"Printing {job.Kind} {job.Id}...");
            var template = _templates.Find(job.TemplateId, job.Kind)
                ?? throw new InvalidOperationException($"No template for kind '{job.Kind}'.");
            var paper = template.Paper ?? new PaperSizeMm();
            if (paper.WidthMm <= 0) paper.WidthMm = DefaultWidth(job.Kind);
            if (paper.HeightMm <= 0) paper.HeightMm = DefaultHeight(job.Kind);

            var data = job.Data.ValueKind == JsonValueKind.Undefined
                ? JsonDocument.Parse("{}").RootElement
                : job.Data;
            var html = TemplateRenderer.ResolveHtml(job.Html, template.Html, data);
            var png = await _engine.RenderPngAsync(html, paper, cancellationToken);
            using var stream = new MemoryStream(png);
            using var loaded = Image.FromStream(stream);
            using var image = new Bitmap(loaded);

            var settings = _settings.Current;
            if (settings.PreviewOnly || !string.IsNullOrWhiteSpace(settings.PreviewFolder))
            {
                var folder = string.IsNullOrWhiteSpace(settings.PreviewFolder)
                    ? Path.Combine(AppPaths.Root, "preview")
                    : settings.PreviewFolder;
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, $"{job.Kind}-{job.Id}.png");
                image.Save(path);
                AppLog.Info($"Preview saved: {path}");
            }

            if (!settings.PreviewOnly)
            {
                var printer = settings.ResolveForJob(job.PrinterName, job.Kind);
                var copies = job.Copies < 1 ? 1 : job.Copies;
                await RunOnUiAsync(() => WindowsPrinter.PrintImage(
                    printer.WindowsPrinter,
                    image,
                    paper,
                    copies,
                    settings.UseTemplatePaperSettings));
            }

            LastJobSummary = $"{DateTime.Now:HH:mm:ss} printed {job.Kind} {job.Id}";
            AppLog.Info(LastJobSummary);
            JobFinished?.Invoke(job, true, null);
        }
        catch (Exception ex)
        {
            LastJobSummary = $"{DateTime.Now:HH:mm:ss} failed {job.Kind} {job.Id}: {ex.Message}";
            AppLog.Error($"Job {job.Id} failed", ex);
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
