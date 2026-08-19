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
            var page = await _browser!.NewPageAsync();
            try
            {
                var widthPx = MmToPx(paper.WidthMm);
                var heightPx = MmToPx(paper.HeightMm);
                await page.SetViewportSizeAsync(widthPx, heightPx);
                await page.EmulateMediaAsync(new PageEmulateMediaOptions { Media = Media.Print });
                await page.SetContentAsync(html, new PageSetContentOptions { WaitUntil = WaitUntilState.NetworkIdle });
                return await page.ScreenshotAsync(new PageScreenshotOptions
                {
                    Type = ScreenshotType.Png,
                    FullPage = true,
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

    private static int MmToPx(double mm)
    {
        var px = (int)Math.Round(mm / 25.4 * 203);
        return Math.Max(80, px);
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null) await _browser.DisposeAsync();
        _playwright?.Dispose();
        _gate.Dispose();
    }
}
