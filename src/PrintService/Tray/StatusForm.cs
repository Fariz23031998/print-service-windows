using PrintService.Config;

namespace PrintService.Tray;

public sealed class StatusForm : Form
{
    private readonly Label _status = new() { AutoSize = true, Font = new Font("Segoe UI", 11, FontStyle.Bold) };
    private readonly Label _lastJob = new() { AutoSize = true, MaximumSize = new Size(520, 0) };
    private readonly Label _printers = new() { AutoSize = true, MaximumSize = new Size(520, 0) };
    private readonly TextBox _log = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill,
        Font = new Font("Consolas", 9),
    };

    public StatusForm()
    {
        Text = $"Print Service {AppVersion.Display}";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(560, 480);
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = true;
        MaximizeBox = false;
        ShowInTaskbar = true;

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(12),
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
        };
        top.Controls.Add(_status);
        top.Controls.Add(_lastJob);
        top.Controls.Add(_printers);

        var logPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 12) };
        logPanel.Controls.Add(_log);

        Controls.Add(logPanel);
        Controls.Add(top);

        AppLog.LineWritten += OnLogLine;
        FormClosed += (_, _) => AppLog.LineWritten -= OnLogLine;
    }

    private void OnLogLine(string line)
    {
        if (IsDisposed) return;
        if (!IsHandleCreated)
        {
            return;
        }

        void append()
        {
            if (IsDisposed) return;
            _log.AppendText(line + Environment.NewLine);
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(append);
            }
            catch (InvalidOperationException)
            {
                // Handle not ready yet; Bind() reloads the log file when the window is shown.
            }
            return;
        }

        append();
    }

    public void Bind(string logTail)
    {
        _log.Text = logTail;
        _log.SelectionStart = _log.TextLength;
        _log.ScrollToCaret();
    }

    public void UpdateStatus(string status, string lastJob, AppSettings settings)
    {
        _status.Text = status;
        _lastJob.Text = lastJob;
        _printers.Text = FormatPrinters(settings);
    }

    public event Action? ShutdownRequested;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        else if (e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing)
        {
            ShutdownRequested?.Invoke();
        }
        base.OnFormClosing(e);
    }

    private static string FormatPrinters(AppSettings settings)
    {
        var lines = new List<string>();
        if (settings.BarTender is { Enabled: true })
        {
            var doc = string.IsNullOrWhiteSpace(settings.BarTender.DefaultDocument)
                ? "auto"
                : settings.BarTender.DefaultDocument;
            lines.Add($"Label engine: BarTender (default: {doc})");
        }
        else
        {
            lines.Add("Label engine: HTML");
        }

        if (settings.Printers.Count == 0)
        {
            lines.Add("No printers configured.");
            return string.Join(Environment.NewLine, lines);
        }

        lines.AddRange(settings.Printers.Select(printer =>
        {
            var windows = string.IsNullOrWhiteSpace(printer.WindowsPrinter) ? "(not set)" : printer.WindowsPrinter;
            var suffix = printer.Enabled ? "" : " [disabled]";
            return $"{printer.Name} ({printer.Kind}) → {windows}{suffix}";
        }));
        return string.Join(Environment.NewLine, lines);
    }
}
