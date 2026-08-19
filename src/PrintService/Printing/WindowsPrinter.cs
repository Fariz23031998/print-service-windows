using System.Drawing.Printing;
using PrintService.Gateway;

namespace PrintService.Printing;

public static class WindowsPrinter
{
    public static void PrintImage(string printerName, Image image, PaperSizeMm paper, int copies)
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
        document.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
        document.DefaultPageSettings.PaperSize = new PaperSize(
            "PrintService",
            MmToHundredths(paper.WidthMm),
            MmToHundredths(paper.HeightMm));
        document.OriginAtMargins = false;
        document.PrintPage += (_, e) =>
        {
            var dest = e.PageBounds;
            e.Graphics!.DrawImage(bitmap, dest);
            e.HasMorePages = false;
        };
        document.Print();
    }

    public static IReadOnlyList<string> InstalledNames()
        => PrinterSettings.InstalledPrinters.Cast<string>().OrderBy(n => n).ToList();

    private static int MmToHundredths(double mm)
        => Math.Max(1, (int)Math.Round(mm / 25.4 * 100));
}
