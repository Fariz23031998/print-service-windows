using System.Reflection;
using System.Text.Json;

namespace PrintService.Config;

public static class AppVersion
{
    private const int ShortCommitLength = 7;

    static AppVersion()
    {
        var assembly = typeof(AppVersion).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var fallback = assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        if (string.IsNullOrWhiteSpace(informational))
        {
            Version = fallback;
            return;
        }

        var plus = informational.IndexOf('+');
        Version = plus < 0 ? informational : informational[..plus];
        if (plus >= 0 && plus < informational.Length - 1)
        {
            // Build metadata is "<sha>" or "<sha>-dirty"; shorten only the hash.
            var metadata = informational[(plus + 1)..];
            var dash = metadata.IndexOf('-');
            var hash = dash < 0 ? metadata : metadata[..dash];
            var suffix = dash < 0 ? "" : metadata[dash..];
            Commit = (hash.Length > ShortCommitLength ? hash[..ShortCommitLength] : hash) + suffix;
        }
    }

    /// <summary>SemVer product version, e.g. <c>1.1.0</c>.</summary>
    public static string Version { get; }

    /// <summary>Short git commit the build was produced from, when known.</summary>
    public static string? Commit { get; }

    public static string Display => Commit is null ? Version : $"{Version} ({Commit})";

    /// <summary>
    /// Compares the running version with the one recorded on the previous launch, logs any change,
    /// and persists the current version to <see cref="AppPaths.VersionFile"/>.
    /// </summary>
    public static void RecordLaunch()
    {
        try
        {
            var state = Load();
            var now = DateTimeOffset.Now;

            if (state is null)
            {
                var upgradedFromUntracked = File.Exists(AppPaths.SettingsFile);
                state = new VersionState
                {
                    Version = Version,
                    FirstInstalledVersion = upgradedFromUntracked ? null : Version,
                    InstalledAt = now,
                    UpdatedAt = now,
                };
                AppLog.Info(upgradedFromUntracked
                    ? $"Version {Display} (upgraded from an earlier untracked version)."
                    : $"Version {Display} (first launch).");
            }
            else if (!string.Equals(state.Version, Version, StringComparison.OrdinalIgnoreCase))
            {
                var direction = Compare(Version, state.Version) < 0 ? "Downgraded" : "Updated";
                AppLog.Info($"{direction} from {state.Version} to {Display}.");
                state.PreviousVersion = state.Version;
                state.Version = Version;
                state.UpdatedAt = now;
            }
            else
            {
                AppLog.Info($"Version {Display}.");
            }

            state.Commit = Commit;
            state.LastLaunchedAt = now;
            Save(state);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not record version history: {ex.Message}");
        }
    }

    private static int Compare(string a, string b)
    {
        return System.Version.TryParse(a, out var va) && System.Version.TryParse(b, out var vb)
            ? va.CompareTo(vb)
            : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static VersionState? Load()
    {
        if (!File.Exists(AppPaths.VersionFile)) return null;
        try
        {
            var state = JsonSerializer.Deserialize<VersionState>(File.ReadAllText(AppPaths.VersionFile), JsonOptions);
            return string.IsNullOrWhiteSpace(state?.Version) ? null : state;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Save(VersionState state)
    {
        var temp = AppPaths.VersionFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonOptions));
        File.Move(temp, AppPaths.VersionFile, overwrite: true);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private sealed class VersionState
    {
        public string Version { get; set; } = "";
        public string? Commit { get; set; }
        public string? PreviousVersion { get; set; }
        public string? FirstInstalledVersion { get; set; }
        public DateTimeOffset InstalledAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public DateTimeOffset LastLaunchedAt { get; set; }
    }
}
