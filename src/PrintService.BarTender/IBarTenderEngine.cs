namespace PrintService.BarTender;

public sealed record BarTenderDocumentDescriptor(string Name, IReadOnlyList<string> DataSources);

public sealed record BarTenderInspection(string Version, IReadOnlyList<BarTenderDocumentDescriptor> Documents);

public interface IBarTenderEngine : IAsyncDisposable
{
    Task<BarTenderInspection> InspectAsync(string? documentsFolder, CancellationToken cancellationToken = default);

    /// <summary>Named data sources whose design-time value is a {{...}} template expression, keyed by name.</summary>
    Task<IReadOnlyDictionary<string, string>> GetExpressionsAsync(
        string documentPath,
        CancellationToken cancellationToken = default);

    Task PrintAsync(
        string documentPath,
        string windowsPrinter,
        int copies,
        IReadOnlyDictionary<string, string> values,
        CancellationToken cancellationToken = default);

    Task ExportPreviewAsync(
        string documentPath,
        string outputPngPath,
        int dpi,
        IReadOnlyDictionary<string, string> values,
        CancellationToken cancellationToken = default);
}
