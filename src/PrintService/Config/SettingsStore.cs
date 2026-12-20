using System.Text.Json;
using Microsoft.Win32;

namespace PrintService.Config;

public sealed class SettingsStore
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "PrintService";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public AppSettings Current { get; private set; } = new();

    public AppSettings Load()
    {
        var settings = new AppSettings();
        var bundled = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (File.Exists(bundled))
        {
            Merge(settings, File.ReadAllText(bundled));
        }

        if (File.Exists(AppPaths.SettingsFile))
        {
            Merge(settings, File.ReadAllText(AppPaths.SettingsFile));
        }

        if (string.IsNullOrWhiteSpace(settings.StationId))
        {
            settings.StationId = Guid.NewGuid().ToString("N");
        }

        if (string.IsNullOrWhiteSpace(settings.StationName))
        {
            settings.StationName = Environment.MachineName;
        }

        Current = settings;
        Save(settings);
        return settings;
    }

    public void Save(AppSettings settings)
    {
        Current = settings;
        File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(settings, JsonOptions));
        SetStartWithWindows(settings.StartWithWindows);
    }

    public void SetInMemory(AppSettings settings)
    {
        Current = settings;
    }

    public static bool IsStartWithWindowsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
        return key?.GetValue(RunValueName) is string;
    }

    public static void SetStartWithWindows(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, true)
            ?? Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "PrintService.exe");
            key.SetValue(RunValueName, $"\"{exe}\"");
        }
        else
        {
            key.DeleteValue(RunValueName, false);
        }
    }

    private static void Merge(AppSettings target, string json)
    {
        var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
        if (parsed is null) return;
        if (!string.IsNullOrWhiteSpace(parsed.ServerUrl)) target.ServerUrl = parsed.ServerUrl.Trim();
        if (!string.IsNullOrWhiteSpace(parsed.Token)) target.Token = parsed.Token;
        if (!string.IsNullOrWhiteSpace(parsed.StationId)) target.StationId = parsed.StationId.Trim();
        if (!string.IsNullOrWhiteSpace(parsed.StationName)) target.StationName = parsed.StationName.Trim();
        target.LocationId = parsed.LocationId?.Trim() ?? target.LocationId;
        target.PreviewOnly = parsed.PreviewOnly;
        target.StartWithWindows = parsed.StartWithWindows;
        target.UseTemplatePaperSettings = parsed.UseTemplatePaperSettings;
        if (parsed.PreviewFolder is not null) target.PreviewFolder = parsed.PreviewFolder;
        if (parsed.BarTender is not null)
        {
            target.BarTender = parsed.BarTender.Clone();
        }
        if (parsed.Printers is not null)
        {
            target.Printers = parsed.Printers.Select(printer => printer.Clone()).ToList();
        }
    }
}
