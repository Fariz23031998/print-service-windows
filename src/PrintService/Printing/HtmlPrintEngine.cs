using Microsoft.Playwright;
using PrintService.Config;
using PrintService.Gateway;

namespace PrintService.Printing;

public sealed class HtmlPrintEngine : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private IPage? _page;
    private (int width, int height, float scale) _pageKey;

    public async Task WarmUpAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            await EnsureBrowserAsync();
            AppLog.Info($"Chromium ready in {started.ElapsedMilliseconds} ms.");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Chromium warm-up failed; will retry on first job: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<byte[]> RenderPngAsync(string html, PaperSizeMm paper, int dpi, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureBrowserAsync();
            // CSS millimetres are 96 DPI. Keep the viewport in CSS px and scale via
            // DeviceScaleFactor = dpi / 96 so the output matches the printer's exact dot count.
            var effectiveDpi = dpi > 0 ? dpi : 203;
            var widthPx = CssPx(paper.WidthMm);
            var heightPx = CssPx(paper.HeightMm);
            var scaleFactor = (float)Math.Max(0.5, effectiveDpi / 96.0);
            var page = await EnsurePageAsync(widthPx, heightPx, scaleFactor);
            try
            {
                // Load still waits for <img> (including remote product photos); NetworkIdle
                // added a fixed 500 ms idle window to every label.
                await page.SetContentAsync(html, new PageSetContentOptions { WaitUntil = WaitUntilState.Load });
                await page.EvaluateAsync(
                    """
                    async () => {
                      if (document.fonts && document.fonts.ready) await document.fonts.ready;
                      const style = document.createElement("style");
                      style.textContent = "img, canvas, svg image { image-rendering: pixelated !important; }";
                      (document.head || document.documentElement).appendChild(style);

                      const root = document.documentElement;
                      const body = document.body;
                      root.style.zoom = "1";
                      root.style.margin = "0";
                      root.style.overflow = "hidden";
                      if (body) body.style.overflow = "hidden";
                      const box = document.querySelector(".label") || body;
                      if (!box) return;
                      const w = box.scrollWidth || box.getBoundingClientRect().width;
                      const h = box.scrollHeight || box.getBoundingClientRect().height;
                      if (w <= 0 || h <= 0) return;
                      const scale = Math.min(window.innerWidth / w, window.innerHeight / h);
                      if (scale > 0 && Math.abs(scale - 1) > 0.02) root.style.zoom = String(scale);
                    }
                    """);
                return await page.ScreenshotAsync(new PageScreenshotOptions
                {
                    Type = ScreenshotType.Png,
                    FullPage = false,
                });
            }
            catch
            {
                await ResetPageAsync();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IPage> EnsurePageAsync(int widthPx, int heightPx, float scaleFactor)
    {
        var key = (widthPx, heightPx, scaleFactor);
        if (_page is not null && !_page.IsClosed && _pageKey == key)
        {
            return _page;
        }

        await ResetPageAsync();
        _context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = widthPx, Height = heightPx },
            DeviceScaleFactor = scaleFactor,
        });
        _page = await _context.NewPageAsync();
        await _page.EmulateMediaAsync(new PageEmulateMediaOptions { Media = Media.Print });
        _pageKey = key;
        return _page;
    }

    private async Task ResetPageAsync()
    {
        var context = _context;
        _page = null;
        _context = null;
        if (context is null) return;
        try
        {
            await context.DisposeAsync();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Closing Chromium page failed: {ex.Message}");
        }
    }

    private async Task EnsureBrowserAsync()
    {
        if (_browser is not null && _browser.IsConnected) return;
        if (_browser is not null)
        {
            AppLog.Warn("Chromium disconnected; relaunching.");
            _page = null;
            _context = null;
            _browser = null;
        }

        _playwright ??= await Playwright.CreateAsync();
        try
        {
            _browser = await LaunchAsync();
        }
        catch (PlaywrightException)
        {
            AppLog.Info("Installing Chromium for HTML rendering (first run)...");
            var exit = Microsoft.Playwright.Program.Main(["install", "chromium"]);
            if (exit != 0)
            {
                throw new InvalidOperationException($"Playwright chromium install failed with code {exit}.");
            }
            _browser = await LaunchAsync();
        }
    }

    private Task<IBrowser> LaunchAsync()
        => _playwright!.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });

    private static int CssPx(double mm) => Math.Max(1, (int)Math.Round(mm / 25.4 * 96));

    public async ValueTask DisposeAsync()
    {
        await ResetPageAsync();
        if (_browser is not null) await _browser.DisposeAsync();
        _playwright?.Dispose();
        _gate.Dispose();
    }
}
