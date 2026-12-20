using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace PrintService.BarTender.Host;

internal static class Program
{
    private static int Main()
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Console.InputEncoding = utf8NoBom;
        Console.OutputEncoding = utf8NoBom;

        var serializer = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        using var runtime = new BarTenderRuntime();

        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            string id = "";
            try
            {
                var req = serializer.Deserialize<Dictionary<string, object>>(line);
                if (req is null) continue;

                id = GetString(req, "id") ?? "";
                var op = (GetString(req, "op") ?? "").Trim().ToLowerInvariant();
                if (op == "shutdown")
                {
                    WriteResponse(serializer, new Dictionary<string, object?>
                    {
                        ["id"] = id,
                        ["ok"] = true,
                    });
                    break;
                }

                switch (op)
                {
                    case "inspect":
                    {
                        var folder = GetString(req, "folder");
                        var (version, documents) = runtime.Inspect(folder);
                        WriteResponse(serializer, new Dictionary<string, object?>
                        {
                            ["id"] = id,
                            ["ok"] = true,
                            ["version"] = version,
                            ["documents"] = documents,
                        });
                        break;
                    }
                    case "expressions":
                    {
                        var documentPath = GetString(req, "documentPath")
                            ?? throw new ArgumentException("documentPath is required.");
                        WriteResponse(serializer, new Dictionary<string, object?>
                        {
                            ["id"] = id,
                            ["ok"] = true,
                            ["expressions"] = runtime.Expressions(documentPath),
                        });
                        break;
                    }
                    case "print":
                    {
                        var documentPath = GetString(req, "documentPath")
                            ?? throw new ArgumentException("documentPath is required.");
                        var windowsPrinter = GetString(req, "windowsPrinter") ?? "";
                        var copies = GetInt(req, "copies", 1);
                        var values = GetValues(req, "values");
                        runtime.Print(documentPath, windowsPrinter, copies, values);
                        WriteResponse(serializer, new Dictionary<string, object?>
                        {
                            ["id"] = id,
                            ["ok"] = true,
                        });
                        break;
                    }
                    case "preview":
                    {
                        var documentPath = GetString(req, "documentPath")
                            ?? throw new ArgumentException("documentPath is required.");
                        var outputPath = GetString(req, "outputPath")
                            ?? throw new ArgumentException("outputPath is required.");
                        var dpi = GetInt(req, "dpi", 203);
                        var values = GetValues(req, "values");
                        runtime.ExportPreview(documentPath, outputPath, dpi, values);
                        WriteResponse(serializer, new Dictionary<string, object?>
                        {
                            ["id"] = id,
                            ["ok"] = true,
                        });
                        break;
                    }
                    default:
                        throw new InvalidOperationException($"Unknown BarTender host operation '{op}'.");
                }
            }
            catch (Exception ex)
            {
                WriteResponse(serializer, new Dictionary<string, object?>
                {
                    ["id"] = id,
                    ["ok"] = false,
                    ["error"] = ex.Message,
                });
            }
        }

        return 0;
    }

    private static void WriteResponse(JavaScriptSerializer serializer, Dictionary<string, object?> payload)
    {
        Console.Out.WriteLine(BarTenderRuntime.Prefix + serializer.Serialize(payload));
        Console.Out.Flush();
    }

    private static string? GetString(Dictionary<string, object> map, string key)
        => map.TryGetValue(key, out var val) && val is not null ? Convert.ToString(val) : null;

    private static int GetInt(Dictionary<string, object> map, string key, int fallback)
    {
        if (!map.TryGetValue(key, out var val) || val is null) return fallback;
        return int.TryParse(Convert.ToString(val), out var parsed) ? parsed : fallback;
    }

    private static Dictionary<string, string> GetValues(Dictionary<string, object> map, string key)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!map.TryGetValue(key, out var raw) || raw is not IDictionary dict) return result;
        foreach (DictionaryEntry entry in dict)
        {
            var k = Convert.ToString(entry.Key);
            if (string.IsNullOrWhiteSpace(k)) continue;
            result[k!] = entry.Value is null ? "" : Convert.ToString(entry.Value) ?? "";
        }
        return result;
    }
}
