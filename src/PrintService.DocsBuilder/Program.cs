using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;

// Converts a Markdown user guide into a print-ready PDF using headless Microsoft Edge (or Chrome).
// Usage: PrintService.DocsBuilder <input.md> <output.pdf> [version]

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: PrintService.DocsBuilder <input.md> <output.pdf> [version]");
    return 2;
}

var input = Path.GetFullPath(args[0]);
var output = Path.GetFullPath(args[1]);
var version = args.Length > 2 ? args[2] : null;

if (!File.Exists(input))
{
    Console.Error.WriteLine($"Input not found: {input}");
    return 2;
}

var browser = FindBrowser();
if (browser is null)
{
    Console.Error.WriteLine("Microsoft Edge or Google Chrome is required to generate the PDF but neither was found.");
    return 3;
}

var workDir = Path.Combine(Path.GetTempPath(), "PrintService.DocsBuilder", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(workDir);
try
{
    var htmlPath = Path.Combine(workDir, "guide.html");
    File.WriteAllText(htmlPath, BuildHtml(File.ReadAllText(input), version), new UTF8Encoding(false));

    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    if (File.Exists(output)) File.Delete(output);

    var exitCode = PrintToPdf(browser, htmlPath, output, Path.Combine(workDir, "profile"));
    if (!IsPdf(output))
    {
        Console.Error.WriteLine($"PDF was not produced (browser exit code {exitCode}): {output}");
        return 4;
    }

    Console.WriteLine($"Created {output} ({new FileInfo(output).Length / 1024} KB) using {Path.GetFileName(browser)}");
    return 0;
}
finally
{
    try { Directory.Delete(workDir, recursive: true); } catch { /* browser may still hold the profile briefly */ }
}

static string BuildHtml(string markdown, string? version)
{
    var pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();
    var body = Markdown.ToHtml(markdown, pipeline);

    // Links to other repository Markdown files cannot be followed from the PDF; keep their text only.
    body = Regex.Replace(
        body,
        "<a href=\"[^\"#]*\\.md(?:#[^\"]*)?\"[^>]*>(.*?)</a>",
        "$1",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);

    if (!string.IsNullOrWhiteSpace(version))
    {
        var versionLine = $"<p class=\"version\">Version {WebUtility.HtmlEncode(version)}</p>";
        var firstHeadingEnd = body.IndexOf("</h1>", StringComparison.OrdinalIgnoreCase);
        body = firstHeadingEnd < 0
            ? versionLine + body
            : body.Insert(firstHeadingEnd + "</h1>".Length, versionLine);
    }

    return $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <title>Print Service User Guide</title>
        <style>
          @page { size: A4; margin: 18mm 16mm; }
          body { font-family: "Segoe UI", Arial, sans-serif; font-size: 10.5pt; line-height: 1.45; color: #1a1a1a; }
          h1 { font-size: 22pt; margin: 0 0 2pt; border-bottom: 2px solid #1a1a1a; padding-bottom: 4pt; }
          h2 { font-size: 15pt; margin: 18pt 0 6pt; border-bottom: 1px solid #ccc; padding-bottom: 2pt; break-after: avoid; }
          h3 { font-size: 12pt; margin: 12pt 0 4pt; break-after: avoid; }
          p.version { color: #555; margin: 4pt 0 12pt; }
          table { border-collapse: collapse; width: 100%; margin: 6pt 0 10pt; break-inside: auto; }
          tr { break-inside: avoid; }
          th, td { border: 1px solid #bbb; padding: 4pt 6pt; text-align: left; vertical-align: top; }
          th { background: #f0f0f0; }
          code { font-family: Consolas, monospace; font-size: 9.5pt; background: #f3f3f3; padding: 0 2pt; border-radius: 2pt; }
          a { color: #0b57d0; text-decoration: none; }
          ul, ol { padding-left: 20pt; }
          li { margin: 2pt 0; }
        </style>
        </head>
        <body>
        {{body}}
        </body>
        </html>
        """;
}

static string? FindBrowser()
{
    var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    string[] candidates =
    [
        Path.Combine(programFilesX86, @"Microsoft\Edge\Application\msedge.exe"),
        Path.Combine(programFiles, @"Microsoft\Edge\Application\msedge.exe"),
        Path.Combine(programFiles, @"Google\Chrome\Application\chrome.exe"),
        Path.Combine(programFilesX86, @"Google\Chrome\Application\chrome.exe"),
        Path.Combine(localAppData, @"Google\Chrome\Application\chrome.exe"),
    ];
    return candidates.FirstOrDefault(File.Exists);
}

static int PrintToPdf(string browser, string htmlPath, string output, string profileDir)
{
    var start = new ProcessStartInfo(browser)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    // A separate profile keeps headless runs from attaching to a browser the user already has open.
    foreach (var arg in new[]
    {
        "--headless=new",
        "--disable-gpu",
        "--no-first-run",
        "--no-default-browser-check",
        "--disable-extensions",
        "--no-pdf-header-footer",
        $"--user-data-dir={profileDir}",
        $"--print-to-pdf={output}",
        new Uri(htmlPath).AbsoluteUri,
    })
    {
        start.ArgumentList.Add(arg);
    }

    using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {browser}");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(TimeSpan.FromSeconds(90)))
    {
        try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        Console.Error.WriteLine("Browser timed out while printing the PDF.");
        return -1;
    }

    if (process.ExitCode != 0)
    {
        Console.Error.WriteLine(stdout.Result);
        Console.Error.WriteLine(stderr.Result);
    }
    return process.ExitCode;
}

static bool IsPdf(string path)
{
    if (!File.Exists(path) || new FileInfo(path).Length < 1024) return false;
    using var stream = File.OpenRead(path);
    var header = new byte[5];
    return stream.Read(header, 0, header.Length) == header.Length && Encoding.ASCII.GetString(header) == "%PDF-";
}
