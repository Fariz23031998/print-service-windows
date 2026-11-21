using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using PrintService.Config;
using PrintService.Gateway;

namespace PrintService.Printing;

public static class WindowsPrinter
{
    public static void PrintImage(
        string printerName,
        Image image,
        PaperSizeMm paper,
        int copies,
        bool useTemplatePaperSettings = false)
    {
        if (string.IsNullOrWhiteSpace(printerName))
        {
            throw new InvalidOperationException("No Windows printer is assigned.");
        }

        if (!PrinterSettings.InstalledPrinters.Cast<string>().Contains(printerName, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Printer '{printerName}' is not installed.");
        }

        copies = Math.Max(1, copies);
        using var bitmap = new Bitmap(image);
        using var document = new PrintDocument();
        document.PrinterSettings.PrinterName = printerName;
        document.PrinterSettings.Copies = (short)Math.Min(copies, 99);
        document.DocumentName = "PrintService";
        var paperSize = useTemplatePaperSettings
            ? CustomPaper(paper)
            : ResolvePaper(document.PrinterSettings, paper);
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
            $"({bitmap.Width}×{bitmap.Height} px)" +
            (useTemplatePaperSettings ? " [template paper]" : ""));
        document.PrintPage += (_, e) =>
        {
            var graphics = e.Graphics!;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            // GDI origin is already the printable corner (after HardMargin). Drawing the
            // bitmap into MarginBounds keeps the full label visible. Translating by
            // -HardMarginX pushes content off the left of Xprinter XP-360B/365B stock
            // and clips name/price/barcode.
            var dest = e.MarginBounds;
            if (dest.Width <= 0 || dest.Height <= 0)
            {
                dest = e.PageBounds;
            }
            AppLog.Info(
                $"PageBounds={Rect(e.PageBounds)} MarginBounds={Rect(e.MarginBounds)} " +
                $"HardMargin={e.PageSettings.HardMarginX:0.#},{e.PageSettings.HardMarginY:0.#}");
            graphics.DrawImage(bitmap, dest);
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
