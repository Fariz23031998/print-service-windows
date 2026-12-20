namespace PrintService.BarTender;

public static class BarTenderDocumentResolver
{
    public static string ResolveDocumentPath(
        string? documentsFolder,
        string? jobDocument,
        string? defaultDocument,
        string? templateId)
    {
        if (string.IsNullOrWhiteSpace(documentsFolder))
        {
            throw new InvalidOperationException("BarTender documents folder is not configured.");
        }

        var folder = documentsFolder.Trim();
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException($"BarTender documents folder '{folder}' does not exist.");
        }

        var candidate = PickCandidateName(jobDocument, defaultDocument, templateId);
        if (string.IsNullOrWhiteSpace(candidate))
        {
            throw new InvalidOperationException(
                "No BarTender document was specified for the job and no default document is configured.");
        }

        var ext = Path.GetExtension(candidate);
        if (string.IsNullOrEmpty(ext))
        {
            candidate += ".btw";
        }
        else if (!string.Equals(ext, ".btw", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"BarTender document '{candidate}' must be a .btw file.");
        }

        var rootFull = Path.GetFullPath(folder)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(rootFull, candidate));

        if (!fullPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"BarTender document '{candidate}' is outside the configured documents folder.");
        }

        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException(
                $"BarTender document '{Path.GetFileName(fullPath)}' was not found in '{folder}'.",
                fullPath);
        }

        return fullPath;
    }

    private static string? PickCandidateName(
        string? jobDocument,
        string? defaultDocument,
        string? templateId)
    {
        if (!string.IsNullOrWhiteSpace(jobDocument))
        {
            return jobDocument.Trim();
        }

        if (!string.IsNullOrWhiteSpace(defaultDocument))
        {
            return defaultDocument.Trim();
        }

        if (!string.IsNullOrWhiteSpace(templateId))
        {
            var trimmed = templateId.Trim();
            return trimmed.EndsWith(".btw", StringComparison.OrdinalIgnoreCase)
                ? trimmed
                : $"{trimmed}.btw";
        }

        return null;
    }
}
