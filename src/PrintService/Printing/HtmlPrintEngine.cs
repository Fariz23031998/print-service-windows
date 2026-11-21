using Microsoft.Playwright;
using PrintService.Config;
using PrintService.Gateway;

namespace PrintService.Printing;

public sealed class HtmlPrintEngine : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private bool _browsersInstalled;

    public async Task<byte[]> RenderPngAsync(string html, PaperSizeMm paper, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureBrowserAsync();
            // CSS millimetres are 96 DPI. The viewport must use that same scale so a
            // 58×30mm template fills the bitmap instead of sitting in the corner.
            var widthPx = CssPx(paper.WidthMm);
            var heightPx = CssPx(paper.HeightMm);
            await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
            {
                ViewportSize = new ViewportSize { Width = widthPx, Height = heightPx },
                DeviceScaleFactor = 2,
            });
            var page = await context.NewPageAsync();
            try
            {
                await page.EmulateMediaAsync(new PageEmulateMediaOptions { Media = Media.Print });
                await page.SetContentAsync(html, new PageSetContentOptions { WaitUntil = WaitUntilState.NetworkIdle });
                await page.EvaluateAsync(
                    """
                    () => {
                      const root = document.documentElement;
                      const body = document.body;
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
            finally
            {
                await page.CloseAsync();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureBrowserAsync()
    {
        if (!_browsersInstalled)
        {
            AppLog.Info("Installing Chromium for HTML rendering (first run)...");
            var exit = Microsoft.Playwright.Program.Main(["install", "chromium"]);
            if (exit != 0)
            {
                throw new InvalidOperationException($"Playwright chromium install failed with code {exit}.");
            }
            _browsersInstalled = true;
        }

        _playwright ??= await Playwright.CreateAsync();
        _browser ??= await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
        });
    }

    private static int CssPx(double mm) => Math.Max(1, (int)Math.Round(mm / 25.4 * 96));

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null) await _browser.DisposeAsync();
        _playwright?.Dispose();
        _gate.Dispose();
    }
}
