using System.Text.Json;
using PrintService.Config;
using PrintService.Gateway;

namespace PrintService.Templates;

public sealed class TemplateStore
{
    private readonly object _gate = new();
    private List<PrintTemplate> _templates = [];

    public IReadOnlyList<PrintTemplate> All
    {
        get
        {
            lock (_gate) return _templates.ToList();
        }
    }

    public void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(AppPaths.TemplatesFile)) return;
            var json = File.ReadAllText(AppPaths.TemplatesFile);
            var list = JsonSerializer.Deserialize<List<PrintTemplate>>(json, ProtocolJson.Options);
            if (list is null) return;
            lock (_gate) _templates = list;
            AppLog.Info($"Loaded {_templates.Count} cached templates.");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not load cached templates: {ex.Message}");
        }
    }

    public void Replace(IReadOnlyList<PrintTemplate> templates)
    {
        lock (_gate)
        {
            _templates = templates.ToList();
            File.WriteAllText(
                AppPaths.TemplatesFile,
                JsonSerializer.Serialize(_templates, ProtocolJson.Options));
        }
        AppLog.Info($"Templates updated ({templates.Count}).");
    }

    public PrintTemplate? Find(string? templateId, string kind)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(templateId))
            {
                var exact = _templates.FirstOrDefault(t =>
                    string.Equals(t.Id, templateId, StringComparison.OrdinalIgnoreCase));
                if (exact is not null) return exact;
            }

            return _templates.FirstOrDefault(t =>
                string.Equals(t.Kind, kind, StringComparison.OrdinalIgnoreCase));
        }
    }
}
