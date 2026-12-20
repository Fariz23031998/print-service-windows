using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Win32;

namespace PrintService.BarTender.Host;

internal sealed class BarTenderRuntime : IDisposable
{
    private const string SdkDllName = "Seagull.BarTender.Print.dll";
    private const string ResponsePrefix = "@@BT@@";

    private readonly Dictionary<string, CachedDoc> _docCache = new(StringComparer.OrdinalIgnoreCase);
    private string? _installDir;
    private Assembly? _sdkAssembly;
    private object? _engine;
    private bool _resolverInstalled;

    private sealed class CachedDoc
    {
        public DateTime LastWriteUtc { get; set; }
        public long Length { get; set; }
        public List<string> DataSources { get; set; } = new();
        public Dictionary<string, string> Expressions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static string Prefix => ResponsePrefix;

    public (string Version, List<Dictionary<string, object>> Documents) Inspect(string? folder)
    {
        EnsureStarted();
        var version = GetPropertyString(_engine!, "Version") ?? "";
        var docs = new List<Dictionary<string, object>>();

        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
        {
            var files = Directory.GetFiles(folder!, "*.btw", SearchOption.TopDirectoryOnly)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var file in files)
            {
                var cached = GetCachedDoc(file);
                docs.Add(new Dictionary<string, object>
                {
                    ["name"] = Path.GetFileName(file),
                    ["dataSources"] = cached.DataSources,
                });
            }
        }

        return (version, docs);
    }

    /// <summary>Named data sources whose design-time value is a {{...}} template expression.</summary>
    public Dictionary<string, string> Expressions(string documentPath)
    {
        EnsureStarted();
        return GetCachedDoc(documentPath).Expressions;
    }

    private CachedDoc GetCachedDoc(string path)
    {
        var file = Path.GetFullPath(path);
        var info = new FileInfo(file);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"BarTender document not found: {file}", file);
        }

        if (_docCache.TryGetValue(file, out var cached)
            && cached.LastWriteUtc == info.LastWriteTimeUtc
            && cached.Length == info.Length)
        {
            return cached;
        }

        cached = ReadDocument(file);
        cached.LastWriteUtc = info.LastWriteTimeUtc;
        cached.Length = info.Length;
        _docCache[file] = cached;
        return cached;
    }

    public void Print(
        string documentPath,
        string windowsPrinter,
        int copies,
        Dictionary<string, string> values)
    {
        EnsureStarted();
        var format = OpenDocument(documentPath);
        try
        {
            ApplySubStrings(format, values);

            var printSetup = GetProperty(format, "PrintSetup")
                ?? throw new InvalidOperationException("BarTender document PrintSetup is unavailable.");

            if (!string.IsNullOrWhiteSpace(windowsPrinter))
            {
                SetProperty(printSetup, "PrinterName", windowsPrinter);
            }

            var safeCopies = Math.Max(1, copies);
            if (GetPropertyBool(printSetup, "SupportsIdenticalCopies"))
            {
                SetProperty(printSetup, "IdenticalCopiesOfLabel", safeCopies);
            }
            else if (GetPropertyBool(printSetup, "SupportsSerializedLabels"))
            {
                SetProperty(printSetup, "NumberOfSerializedLabels", safeCopies);
            }

            var messagesType = _sdkAssembly!.GetType("Seagull.BarTender.Print.Messages", throwOnError: true)!;
            var printMethod = format.GetType().GetMethod(
                "Print",
                new[] { typeof(string), messagesType.MakeByRefType() })
                ?? throw new MissingMethodException("LabelFormatDocument.Print(string, out Messages) not found.");

            var args = new object?[] { "PrintService", null };
            var resultObj = printMethod.Invoke(format, args);
            var resultName = resultObj?.ToString() ?? "";
            var errorMessages = ExtractMessages(args[1], errorsOnly: string.Equals(resultName, "Success", StringComparison.OrdinalIgnoreCase));

            if (!string.Equals(resultName, "Success", StringComparison.OrdinalIgnoreCase) || errorMessages.Count > 0)
            {
                var detail = errorMessages.Count > 0
                    ? string.Join("; ", errorMessages)
                    : $"Print returned {resultName}.";
                throw new InvalidOperationException($"BarTender print failed: {detail}");
            }
        }
        finally
        {
            CloseDocument(format);
        }
    }

    public void ExportPreview(
        string documentPath,
        string outputPngPath,
        int dpi,
        Dictionary<string, string> values)
    {
        EnsureStarted();
        var format = OpenDocument(documentPath);
        try
        {
            ApplySubStrings(format, values);

            var directory = Path.GetDirectoryName(outputPngPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var imageTypeEnum = _sdkAssembly!.GetType("Seagull.BarTender.Print.ImageType", throwOnError: true)!;
            var colorDepthEnum = _sdkAssembly.GetType("Seagull.BarTender.Print.ColorDepth", throwOnError: true)!;
            var resolutionType = _sdkAssembly.GetType("Seagull.BarTender.Print.Resolution", throwOnError: true)!;
            var overwriteEnum = _sdkAssembly.GetType("Seagull.BarTender.Print.OverwriteOptions", throwOnError: true)!;

            var pngValue = Enum.Parse(imageTypeEnum, "PNG");
            var colorDepth = Enum.Parse(colorDepthEnum, "ColorDepth24bit");
            var safeDpi = Math.Max(72, Math.Min(3000, dpi > 0 ? dpi : 203));
            var resolution = Activator.CreateInstance(resolutionType, new object[] { safeDpi })!;
            var overwrite = Enum.Parse(overwriteEnum, "Overwrite");

            var exportMethod = format.GetType().GetMethod(
                "ExportImageToFile",
                new[] { typeof(string), imageTypeEnum, colorDepthEnum, resolutionType, overwriteEnum })
                ?? throw new MissingMethodException("LabelFormatDocument.ExportImageToFile not found.");

            exportMethod.Invoke(format, new[] { outputPngPath, pngValue, colorDepth, resolution, overwrite });
        }
        finally
        {
            CloseDocument(format);
        }
    }

    private CachedDoc ReadDocument(string documentPath)
    {
        var format = OpenDocument(documentPath);
        try
        {
            var result = new CachedDoc();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (GetProperty(format, "SubStrings") is IEnumerable subStrings)
            {
                foreach (var sub in subStrings)
                {
                    if (sub is null) continue;
                    var name = GetPropertyString(sub, "Name")?.Trim();
                    if (string.IsNullOrEmpty(name) || !seen.Add(name!)) continue;
                    result.DataSources.Add(name!);

                    var value = GetPropertyString(sub, "Value");
                    if (value is not null && value.Contains("{{"))
                    {
                        result.Expressions[name!] = value;
                    }
                }
            }
            return result;
        }
        finally
        {
            CloseDocument(format);
        }
    }

    private static void ApplySubStrings(object format, Dictionary<string, string> values)
    {
        if (values.Count == 0) return;
        if (GetProperty(format, "SubStrings") is not IEnumerable subStrings) return;

        foreach (var sub in subStrings)
        {
            if (sub is null) continue;
            var name = GetPropertyString(sub, "Name");
            if (!string.IsNullOrEmpty(name) && values.TryGetValue(name!, out var val))
            {
                SetProperty(sub, "Value", val ?? "");
            }
        }
    }

    private object OpenDocument(string documentPath)
    {
        var documents = GetProperty(_engine!, "Documents")
            ?? throw new InvalidOperationException("BarTender Engine.Documents is unavailable.");
        var openMethod = documents.GetType().GetMethod("Open", new[] { typeof(string) })
            ?? throw new MissingMethodException("LabelFormatDocuments.Open(string) not found.");
        try
        {
            return openMethod.Invoke(documents, new object[] { documentPath })
                ?? throw new InvalidOperationException($"Failed to open BarTender document '{documentPath}'.");
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            throw new InvalidOperationException(
                $"Unable to open BarTender document '{Path.GetFileName(documentPath)}': {tie.InnerException.Message}",
                tie.InnerException);
        }
    }

    private void CloseDocument(object? format)
    {
        if (format is null || _sdkAssembly is null) return;
        try
        {
            var saveOptionsEnum = _sdkAssembly.GetType("Seagull.BarTender.Print.SaveOptions", throwOnError: false);
            if (saveOptionsEnum is not null)
            {
                var doNotSave = Enum.Parse(saveOptionsEnum, "DoNotSaveChanges");
                var closeMethod = format.GetType().GetMethod("Close", new[] { saveOptionsEnum });
                closeMethod?.Invoke(format, new[] { doNotSave });
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    private static List<string> ExtractMessages(object? messagesObj, bool errorsOnly)
    {
        var list = new List<string>();
        if (messagesObj is not IEnumerable messages) return list;
        foreach (var msg in messages)
        {
            if (msg is null) continue;
            var severity = GetProperty(msg, "Severity")?.ToString() ?? "";
            if (errorsOnly && !string.Equals(severity, "Error", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var text = GetPropertyString(msg, "Text")?.Trim();
            if (!string.IsNullOrEmpty(text))
            {
                list.Add(text!);
            }
        }
        return list;
    }

    private void EnsureStarted()
    {
        if (_engine is not null) return;

        _installDir ??= FindBarTenderDirectory();
        if (string.IsNullOrWhiteSpace(_installDir))
        {
            throw new InvalidOperationException(
                "BarTender not installed or not Automation edition (Seagull.BarTender.Print.dll was not found).");
        }

        if (!_resolverInstalled)
        {
            var baseDir = _installDir!;
            AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
            {
                var simpleName = new AssemblyName(args.Name).Name;
                if (string.IsNullOrWhiteSpace(simpleName)) return null;
                var candidate = Path.Combine(baseDir, simpleName + ".dll");
                if (File.Exists(candidate)) return Assembly.LoadFrom(candidate);
                var sdkCandidate = Path.Combine(baseDir, "SDK", "Assemblies", simpleName + ".dll");
                if (File.Exists(sdkCandidate)) return Assembly.LoadFrom(sdkCandidate);
                return null;
            };
            _resolverInstalled = true;
        }

        var dllPath = Path.Combine(_installDir!, SdkDllName);
        if (!File.Exists(dllPath))
        {
            dllPath = Path.Combine(_installDir!, "SDK", "Assemblies", SdkDllName);
        }
        if (!File.Exists(dllPath))
        {
            throw new InvalidOperationException(
                "BarTender not installed or not Automation edition (Seagull.BarTender.Print.dll was not found).");
        }

        try
        {
            _sdkAssembly = Assembly.LoadFrom(dllPath);
            var engineType = _sdkAssembly.GetType("Seagull.BarTender.Print.Engine", throwOnError: true)!;
            _engine = Activator.CreateInstance(engineType, new object[] { true });
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            throw new InvalidOperationException(
                $"BarTender not installed or not Automation edition: {tie.InnerException.Message}",
                tie.InnerException);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"BarTender not installed or not Automation edition: {ex.Message}",
                ex);
        }
    }

    private static string? FindBarTenderDirectory()
    {
        var envDir = Environment.GetEnvironmentVariable("BARTENDER_SDK_DIR");
        if (!string.IsNullOrWhiteSpace(envDir) && HasSdkDll(envDir!))
        {
            return envDir;
        }

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var appPath = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\bartend.exe");
                if (appPath is not null)
                {
                    var pathVal = appPath.GetValue("Path") as string;
                    if (!string.IsNullOrWhiteSpace(pathVal) && HasSdkDll(pathVal!))
                    {
                        return pathVal!.TrimEnd('\\');
                    }
                    var exeVal = appPath.GetValue(null) as string;
                    if (!string.IsNullOrWhiteSpace(exeVal))
                    {
                        var dir = Path.GetDirectoryName(exeVal!.Trim('"'));
                        if (!string.IsNullOrWhiteSpace(dir) && HasSdkDll(dir!))
                        {
                            return dir;
                        }
                    }
                }
            }
            catch
            {
                // Ignore registry errors and continue scanning Program Files
            }
        }

        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var seagull = Path.Combine(root, "Seagull");
            if (!Directory.Exists(seagull)) continue;
            var dirs = Directory.GetDirectories(seagull, "BarTender*")
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase);
            foreach (var dir in dirs)
            {
                if (HasSdkDll(dir)) return dir;
            }
        }

        return null;
    }

    private static bool HasSdkDll(string dir)
        => File.Exists(Path.Combine(dir, SdkDllName))
           || File.Exists(Path.Combine(dir, "SDK", "Assemblies", SdkDllName));

    private static object? GetProperty(object target, string name)
        => target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(target);

    private static string? GetPropertyString(object target, string name)
        => GetProperty(target, name)?.ToString();

    private static bool GetPropertyBool(object target, string name)
        => GetProperty(target, name) is bool b && b;

    private static void SetProperty(object target, string name, object? value)
        => target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.SetValue(target, value);

    public void Dispose()
    {
        if (_engine is null) return;
        try
        {
            if (_sdkAssembly is not null)
            {
                var saveOptionsEnum = _sdkAssembly.GetType("Seagull.BarTender.Print.SaveOptions", throwOnError: false);
                if (saveOptionsEnum is not null)
                {
                    var doNotSave = Enum.Parse(saveOptionsEnum, "DoNotSaveChanges");
                    var stopMethod = _engine.GetType().GetMethod("Stop", new[] { saveOptionsEnum });
                    stopMethod?.Invoke(_engine, new[] { doNotSave });
                }
            }
            if (_engine is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
        catch
        {
            // Ignore shutdown errors
        }
        finally
        {
            _engine = null;
        }
    }
}
