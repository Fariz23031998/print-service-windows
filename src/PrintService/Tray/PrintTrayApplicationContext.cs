using Microsoft.Win32;
using PrintService.BarTender;
using PrintService.Config;
using PrintService.Gateway;
using PrintService.Printing;
using PrintService.Templates;

namespace PrintService.Tray;

public sealed class PrintTrayApplicationContext : ApplicationContext
{
    private readonly SettingsStore _settings = new();
    private readonly TemplateStore _templates = new();
    private readonly BarTenderEngine _barTender = new();
    private readonly PrintGatewayClient _gateway;
    private readonly PrintJobProcessor _processor;
    private readonly NotifyIcon _icon;
    private readonly StatusForm _statusForm = new();
    private readonly ToolStripMenuItem _statusItem = new() { Enabled = false };
    private readonly ToolStripMenuItem _pauseItem = new("Pause printing");
    private Icon? _connectedIcon;
    private Icon? _offlineIcon;
    private Icon? _busyIcon;
    private int _exiting;

    public PrintTrayApplicationContext()
    {
        AppVersion.RecordLaunch();
        _settings.Load();
        _templates.LoadFromDisk();
        _gateway = new PrintGatewayClient(_settings, _barTender);
        _processor = new PrintJobProcessor(_settings, _templates, SynchronizationContext.Current!, _barTender);

        _connectedIcon = TrayIcons.Create(Color.ForestGreen);
        _offlineIcon = TrayIcons.Create(Color.Gray);
        _busyIcon = TrayIcons.Create(Color.Goldenrod);

        _icon = new NotifyIcon
        {
            Icon = _offlineIcon,
            Visible = true,
            Text = TrayText("Offline"),
            ContextMenuStrip = BuildMenu(),
        };
        _icon.DoubleClick += (_, _) => ShowStatus();

        _gateway.StatusChanged += (status, text) => Ui(() =>
        {
            _statusItem.Text = text;
            _icon.Text = TrayText(text);
            _icon.Icon = status == GatewayStatus.Connected ? _connectedIcon : _offlineIcon;
            RefreshStatusWindow();
        });
        _gateway.HelloReceived += (templates, jobs) =>
        {
            _templates.Replace(templates);
            foreach (var job in jobs) EnqueueJob(job);
        };
        _gateway.TemplatesReceived += templates => _templates.Replace(templates);
        _gateway.PrintReceived += EnqueueJob;
        _processor.JobFinished += (job, ok, error) =>
        {
            _ = _gateway.SendResultAsync(job.Id, ok, error);
            Ui(RefreshStatusWindow);
        };
        _processor.Progress += message => AppLog.Info(message);

        _ = _statusForm.Handle;
        _statusForm.ShutdownRequested += RequestExit;
        SystemEvents.SessionEnding += OnSessionEnding;
        _statusForm.Bind(AppLog.Tail());
        RefreshStatusWindow();
        _processor.Start();
        _gateway.Start();
        AppLog.Info($"Print Service {AppVersion.Display} started.");
    }

    private void EnqueueJob(PrintJob job)
    {
        if (_processor.Enqueue(job) == EnqueueResult.AlreadyPrinted)
        {
            // The server never got our result; confirm again instead of printing a second copy.
            _ = _gateway.SendResultAsync(job.Id, true, null);
        }
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        _pauseItem.Click += (_, _) =>
        {
            _processor.Paused = !_processor.Paused;
            _pauseItem.Text = _processor.Paused ? "Resume printing" : "Pause printing";
            AppLog.Info(_processor.Paused ? "Printing paused." : "Printing resumed.");
        };
        menu.Items.Add(_pauseItem);
        menu.Items.Add("Reconnect", null, (_, _) => _gateway.Reconnect());
        var printers = new ToolStripMenuItem("Printers");
        printers.DropDownOpening += (_, _) =>
        {
            printers.DropDownItems.Clear();
            var configured = _settings.Current.Printers;
            if (configured.Count == 0)
            {
                printers.DropDownItems.Add("No printers");
                return;
            }

            foreach (var printer in configured)
            {
                var suffix = printer.Enabled ? "" : " [off]";
                printers.DropDownItems.Add(
                    $"{printer.Name} ({printer.Kind}): {OrDash(printer.WindowsPrinter)}{suffix}");
            }
        };
        menu.Items.Add(printers);
        menu.Items.Add("Settings...", null, (_, _) => OpenSettings());
        menu.Items.Add("Open log folder", null, (_, _) =>
        {
            Directory.CreateDirectory(AppPaths.LogDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = AppPaths.LogDirectory,
                UseShellExecute = true,
            });
        });
        menu.Items.Add("User guide", null, (_, _) => OpenUserGuide());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem($"Version {AppVersion.Display}") { Enabled = false });
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        return menu;
    }

    private static void OpenUserGuide()
    {
        var path = AppPaths.UserGuidePdf;
        if (!File.Exists(path))
        {
            AppLog.Warn($"User guide not found: {path}");
            MessageBox.Show(
                $"The user guide was not found:{Environment.NewLine}{path}{Environment.NewLine}{Environment.NewLine}Reinstall Print Service to restore it.",
                "Print Service",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not open user guide '{path}': {ex.Message}");
            MessageBox.Show(
                $"Could not open the user guide. Make sure a PDF viewer (such as Microsoft Edge) is installed.{Environment.NewLine}{Environment.NewLine}{path}",
                "Print Service",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void OpenSettings()
    {
        using var form = new SettingsForm(_settings.Current, _barTender);
        if (form.ShowDialog() != DialogResult.OK) return;
        var previous = _settings.Current;
        var next = form.Result;
        var reconnect = !string.Equals(previous.ServerUrl, next.ServerUrl, StringComparison.Ordinal)
            || previous.Token != next.Token
            || !string.Equals(previous.StationId, next.StationId, StringComparison.Ordinal)
            || !string.Equals(previous.StationName, next.StationName, StringComparison.Ordinal)
            || !string.Equals(previous.LocationId, next.LocationId, StringComparison.Ordinal);
        _settings.Save(next);
        WindowsPrinter.ClearCache();
        _gateway.RefreshDocumentWatcher();
        AppLog.Info("Settings saved.");
        if (reconnect || _gateway.Status != GatewayStatus.Connected)
        {
            _gateway.Reconnect();
        }
        else
        {
            _ = _gateway.SendPrintersAsync();
        }
        RefreshStatusWindow();
    }

    private void ShowStatus()
    {
        _statusForm.Bind(AppLog.Tail());
        RefreshStatusWindow();
        _statusForm.Show();
        _statusForm.Activate();
    }

    private void RefreshStatusWindow()
    {
        _statusForm.UpdateStatus(
            $"Status: {_gateway.StatusText}",
            _processor.LastJobSummary,
            _settings.Current);
    }

    private void Ui(Action action)
    {
        if (_statusForm.IsHandleCreated)
        {
            _statusForm.BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    public void RequestExit()
    {
        if (Interlocked.Exchange(ref _exiting, 1) != 0) return;
        Ui(ExitThread);
    }

    private void OnSessionEnding(object sender, SessionEndingEventArgs e) => RequestExit();

    protected override void ExitThreadCore()
    {
        Interlocked.Exchange(ref _exiting, 1);
        SystemEvents.SessionEnding -= OnSessionEnding;
        _statusForm.ShutdownRequested -= RequestExit;
        _icon.Visible = false;
        _gateway.Dispose();
        _connectedIcon?.Dispose();
        _offlineIcon?.Dispose();
        _busyIcon?.Dispose();
        _icon.Dispose();
        _statusForm.Dispose();
        base.ExitThreadCore();
    }

    internal async Task DisposeEnginesAsync()
    {
        try { await _processor.DisposeAsync(); } catch { /* ignore */ }
        try { await _barTender.DisposeAsync(); } catch { /* ignore */ }
    }

    private static string OrDash(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;

    // NotifyIcon.Text throws above 127 characters.
    private static string TrayText(string status)
    {
        var text = $"Print Service {AppVersion.Version} — {status}";
        return text.Length <= 127 ? text : text[..127];
    }
}

internal static class TrayIcons
{
    public static Icon Create(Color color)
    {
        var bmp = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            using var brush = new SolidBrush(color);
            g.FillEllipse(brush, 1, 1, 14, 14);
            using var pen = new Pen(Color.White, 1);
            g.DrawEllipse(pen, 1, 1, 14, 14);
        }
        var icon = Icon.FromHandle(bmp.GetHicon());
        return (Icon)icon.Clone();
    }
}
