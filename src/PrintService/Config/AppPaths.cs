namespace PrintService.Config;

public static class AppPaths
{
    public static string Root
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "PrintService");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string TemplatesFile => Path.Combine(Root, "templates.json");
    public static string VersionFile => Path.Combine(Root, "version.json");
    public static string UserGuidePdf => Path.Combine(AppContext.BaseDirectory, "docs", "UserGuide.pdf");
    public static string LogDirectory
    {
        get
        {
            var dir = Path.Combine(Root, "logs");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
