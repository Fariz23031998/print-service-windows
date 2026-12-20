using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using PrintService.Config;
using PrintService.Gateway;

namespace PrintService.Printing;

public static class WindowsPrinter
{
    // Driver queries cost tens of milliseconds per job; settings changes call ClearCache().
    private static readonly ConcurrentDictionary<string, int> DriverDpiCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<(string, int, int), PaperSize> PaperCache = new();

    public static void ClearCache()
    {
        DriverDpiCache.Clear();
        PaperCache.Clear();
    }

    public static int GetDpi(string? printerName, int overrideDpi, string? kind = null)
    {
        var isInvoice = NamedPrinter.NormalizeKind(kind) == "invoice";
        if (overrideDpi > 0)
        {
            AppLog.Info($"Resolved DPI={overrideDpi} (printer override) for '{printerName ?? "(preview)"}'");
            return overrideDpi;
        }

        var dpi = 0;
        if (!string.IsNullOrWhiteSpace(printerName) && !DriverDpiCache.TryGetValue(printerName, out dpi))
        {
            dpi = QueryDriverDpi(printerName);
            if (dpi > 0) DriverDpiCache[printerName] = dpi;
        }
        var source = dpi > 0 ? "driver" : "default";

        if (dpi <= 0)
        {
            dpi = isInvoice ? 300 : 203;
            source = "default";
        }

        if (isInvoice && dpi > 300)
        {
            dpi = 300;
            source += ", invoice cap";
        }

        AppLog.Info($"Resolved DPI={dpi} ({source}) for '{printerName ?? "(preview)"}'");
        return dpi;
    }

    private static int QueryDriverDpi(string printerName)
    {
        try
        {
            var settings = new PrinterSettings { PrinterName = printerName };
            if (!settings.IsValid) return 0;
            var resX = settings.DefaultPageSettings.PrinterResolution.X;
            if (resX > 0) return resX;
            using var measurement = settings.CreateMeasurementGraphics();
            return Math.Max(0, (int)Math.Round(measurement.DpiX));
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not query DPI for '{printerName}': {ex.Message}");
            return 0;
        }
    }

    public static void PrintImage(
        string printerName,
        Image image,
        PaperSizeMm paper,
        int copies,
        int dpi,
        bool useTemplatePaperSettings = false)
    {
        if (string.IsNullOrWhiteSpace(printerName))
        {
            throw new InvalidOperationException("No Windows printer is assigned.");
        }

        using var document = new PrintDocument();
        document.PrinterSettings.PrinterName = printerName;
        if (!document.PrinterSettings.IsValid)
        {
            throw new InvalidOperationException($"Printer '{printerName}' is not installed.");
        }

        copies = Math.Max(1, copies);
        var effectiveDpi = dpi > 0 ? dpi : 203;
        using var bitmap = image is Bitmap srcBitmap
            ? srcBitmap.Clone(new Rectangle(0, 0, srcBitmap.Width, srcBitmap.Height), srcBitmap.PixelFormat)
            : new Bitmap(image);
        bitmap.SetResolution(effectiveDpi, effectiveDpi);
        document.PrinterSettings.Copies = (short)Math.Min(copies, 99);
        document.DocumentName = "PrintService";
        var paperSize = useTemplatePaperSettings
            ? CustomPaper(paper)
            : PaperCache.GetOrAdd(
                (printerName, MmToHundredths(paper.WidthMm), MmToHundredths(paper.HeightMm)),
                _ => ResolvePaper(document.PrinterSettings, paper));
        var landscape = useTemplatePaperSettings && IsLandscape(paper);
        var margins = new Margins(0, 0, 0, 0);
        document.DefaultPageSettings.Margins = margins;
        document.DefaultPageSettings.PaperSize = paperSize;
        document.DefaultPageSettings.Landscape = landscape;
        document.PrinterSettings.DefaultPageSettings.Margins = margins;
        document.PrinterSettings.DefaultPageSettings.PaperSize = paperSize;
        document.PrinterSettings.DefaultPageSettings.Landscape = landscape;
        document.OriginAtMargins = false;
        document.QueryPageSettings += (_, e) =>
        {
            e.PageSettings.PaperSize = paperSize;
            e.PageSettings.Margins = new Margins(0, 0, 0, 0);
            e.PageSettings.Landscape = landscape;
        };
        AppLog.Info(
            $"Printing {paper.WidthMm:0.#}×{paper.HeightMm:0.#} mm " +
            $"({(landscape ? "landscape" : "portrait")}) on {paperSize.PaperName} " +
            $"({bitmap.Width}×{bitmap.Height} px @ {effectiveDpi} DPI, {bitmap.PixelFormat})" +
            (useTemplatePaperSettings ? " [template paper]" : ""));
        document.PrintPage += (_, e) =>
        {
            var graphics = e.Graphics!;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.SmoothingMode = SmoothingMode.None;

            if (graphics.DpiX > 0 && graphics.DpiY > 0
                && Math.Abs(graphics.DpiX - effectiveDpi) <= 2f
                && Math.Abs(graphics.DpiY - effectiveDpi) <= 2f)
            {
                bitmap.SetResolution(graphics.DpiX, graphics.DpiY);
            }

            // GDI origin is already the printable corner (after HardMargin). Drawing the
            // bitmap at MarginBounds.Location keeps the full label visible. Translating by
            // -HardMarginX pushes content off the left of Xprinter XP-360B/365B stock
            // and clips name/price/barcode.
            var dest = e.MarginBounds;
            if (dest.Width <= 0 || dest.Height <= 0)
            {
                dest = e.PageBounds;
            }

            var naturalWidth = bitmap.Width * 100f / bitmap.HorizontalResolution;
            var naturalHeight = bitmap.Height * 100f / bitmap.VerticalResolution;
            AppLog.Info(
                $"PageBounds={Rect(e.PageBounds)} MarginBounds={Rect(e.MarginBounds)} " +
                $"NaturalSize={naturalWidth:0.#}x{naturalHeight:0.#} DeviceDpi={graphics.DpiX:0.#}x{graphics.DpiY:0.#} " +
                $"HardMargin={e.PageSettings.HardMarginX:0.#},{e.PageSettings.HardMarginY:0.#}");

            if (naturalWidth > dest.Width * 1.02f || naturalHeight > dest.Height * 1.02f)
            {
                AppLog.Warn(
                    $"Bitmap natural size ({naturalWidth:0.#}x{naturalHeight:0.#}) exceeds MarginBounds " +
                    $"({dest.Width}x{dest.Height}) by >2%; fitting to bounds.");
                graphics.DrawImage(bitmap, dest);
            }
            else
            {
                graphics.DrawImage(bitmap, dest.X, dest.Y);
            }
            e.HasMorePages = false;
        };
        document.Print();
    }

    private static string Rect(Rectangle r)
        => $"{r.X},{r.Y} {r.Width}x{r.Height}";

    public static IReadOnlyList<string> InstalledNames()
        => PrinterSettings.InstalledPrinters.Cast<string>().OrderBy(n => n).ToList();

    private static bool IsLandscape(PaperSizeMm paper)
        => string.Equals(paper.Orientation?.Trim(), "landscape", StringComparison.OrdinalIgnoreCase);

    private static PaperSize CustomPaper(PaperSizeMm paper)
    {
        var width = MmToHundredths(paper.WidthMm);
        var height = MmToHundredths(paper.HeightMm);
        return new PaperSize("Label", width, height) { RawKind = (int)PaperKind.Custom };
    }

    private static PaperSize ResolvePaper(PrinterSettings settings, PaperSizeMm paper)
    {
        var width = MmToHundredths(paper.WidthMm);
        var height = MmToHundredths(paper.HeightMm);
        var current = settings.DefaultPageSettings.PaperSize;
        if (current is not null && PaperDelta(current, width, height) <= 4)
        {
            return current;
        }

        PaperSize? match = null;
        var bestDelta = int.MaxValue;
        foreach (PaperSize candidate in settings.PaperSizes)
        {
            var delta = PaperDelta(candidate, width, height);
            if (delta < bestDelta)
            {
                match = candidate;
                bestDelta = delta;
            }
        }

        if (match is not null && bestDelta <= 4)
        {
            return match;
        }

        return new PaperSize("Label", width, height) { RawKind = (int)PaperKind.Custom };
    }

    private static int PaperDelta(PaperSize candidate, int width, int height)
        => Math.Abs(candidate.Width - width) + Math.Abs(candidate.Height - height);

    private static int MmToHundredths(double mm)
        => Math.Max(1, (int)Math.Round(mm / 25.4 * 100));
}
