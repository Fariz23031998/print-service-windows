using PrintService.BarTender;
using PrintService.Config;

namespace PrintService.Tray;

public sealed class SettingsForm : Form
{
    private readonly IBarTenderEngine? _barTender;
    private readonly TextBox _serverUrl = new();
    private readonly TextBox _token = new() { UseSystemPasswordChar = true };
    private readonly TextBox _stationId = new();
    private readonly TextBox _stationName = new();
    private readonly TextBox _locationId = new();
    private readonly ListView _printerList = new()
    {
        View = View.Details,
        FullRowSelect = true,
        HideSelection = false,
        MultiSelect = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        Dock = DockStyle.Fill,
    };
    private readonly CheckBox _useBarTender = new()
    {
        AutoSize = true,
        Text = "Use BarTender for labels",
    };
    private readonly TextBox _btFolder = new();
    private readonly Button _btBrowse = new() { Text = "Browse...", AutoSize = true };
    private readonly ComboBox _btDefaultDoc = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly Button _btCheck = new() { Text = "Check BarTender", AutoSize = true };
    private readonly TextBox _previewFolder = new();
    private readonly CheckBox _previewOnly = new()
    {
        AutoSize = true,
        Text = "Preview only (do not send to printer)",
    };
    private readonly CheckBox _useTemplatePaperSettings = new()
    {
        AutoSize = true,
        Text = "Ignore Windows printer paper settings; use label size and orientation from the template",
    };
    private readonly CheckBox _startWithWindows = new()
    {
        AutoSize = true,
        Text = "Start with Windows",
    };

    public AppSettings Result { get; private set; }

    public SettingsForm(AppSettings current, IBarTenderEngine? barTender = null)
    {
        _barTender = barTender;
        Result = current.Clone();
        Text = "Print Service settings";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(660, 820);
        MinimumSize = new Size(580, 740);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            Padding = new Padding(12),
            RowCount = 9,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 9; i++)
        {
            layout.RowStyles.Add(i == 5
                ? new RowStyle(SizeType.Percent, 100)
                : new RowStyle(SizeType.AutoSize));
        }

        AddRow(layout, "Server URL", _serverUrl);
        _serverUrl.PlaceholderText = "ws://127.0.0.1:3000/print-gateway/ws";
        AddRow(layout, "Token", _token);
        AddRow(layout, "Station ID", _stationId);
        AddRow(layout, "Station name", _stationName);
        AddRow(layout, "Location ID", _locationId);

        _printerList.Columns.Add("Name", 145);
        _printerList.Columns.Add("Type", 75);
        _printerList.Columns.Add("Windows printer", 165);
        _printerList.Columns.Add("DPI", 55);
        _printerList.Columns.Add("Enabled", 60);
        _printerList.DoubleClick += (_, _) => EditSelected();

        var printerButtons = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Bottom,
            WrapContents = false,
            Padding = new Padding(0, 6, 0, 0),
        };
        var add = new Button { Text = "Add", AutoSize = true };
        var edit = new Button { Text = "Edit", AutoSize = true };
        var delete = new Button { Text = "Delete", AutoSize = true };
        add.Click += (_, _) => AddPrinter();
        edit.Click += (_, _) => EditSelected();
        delete.Click += (_, _) => DeleteSelected();
        printerButtons.Controls.Add(add);
        printerButtons.Controls.Add(edit);
        printerButtons.Controls.Add(delete);

        var printerPanel = new Panel { Dock = DockStyle.Fill, Height = 170 };
        printerPanel.Controls.Add(_printerList);
        printerPanel.Controls.Add(printerButtons);
        layout.Controls.Add(new Label { Text = "Printers", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top });
        layout.Controls.Add(printerPanel);

        layout.Controls.Add(new Label { Text = "BarTender", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top });
        layout.Controls.Add(BuildBarTenderPanel());

        AddRow(layout, "Preview folder", _previewFolder);

        var flags = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = false,
        };
        flags.Controls.Add(_previewOnly);
        flags.Controls.Add(_useTemplatePaperSettings);
        flags.Controls.Add(_startWithWindows);
        layout.Controls.Add(new Label { Text = "", AutoSize = true });
        layout.Controls.Add(flags);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(12),
            AutoSize = true,
        };
        var save = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        AcceptButton = save;
        CancelButton = cancel;

        Controls.Add(layout);
        Controls.Add(buttons);

        _serverUrl.Text = current.ServerUrl;
        _token.Text = current.Token;
        _stationId.Text = current.StationId;
        _stationName.Text = current.StationName;
        _locationId.Text = current.LocationId;
        _previewFolder.Text = current.PreviewFolder;
        _previewOnly.Checked = current.PreviewOnly;
        _useTemplatePaperSettings.Checked = current.UseTemplatePaperSettings;
        _startWithWindows.Checked = current.StartWithWindows;

        var bt = current.BarTender ?? new BarTenderSettings();
        _useBarTender.Checked = bt.Enabled;
        _btFolder.Text = bt.DocumentsFolder;
        RefreshDocumentCombo(bt.DefaultDocument);
        UpdateBarTenderControlStates();
        RefreshPrinterList();
    }

    private Control BuildBarTenderPanel()
    {
        var box = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 3,
            Margin = new Padding(0, 4, 0, 4),
        };
        box.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
        box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        box.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var topRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0),
        };
        topRow.Controls.Add(_useBarTender);
        topRow.Controls.Add(_btCheck);
        box.Controls.Add(topRow, 0, 0);
        box.SetColumnSpan(topRow, 3);

        _btFolder.Dock = DockStyle.Fill;
        _btFolder.PlaceholderText = @"C:\Labels\BarTender";
        _btFolder.TextChanged += (_, _) => RefreshDocumentCombo(_btDefaultDoc.Text);
        _btBrowse.Click += (_, _) => BrowseDocumentsFolder();

        box.Controls.Add(new Label { Text = "Documents folder", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        box.Controls.Add(_btFolder, 1, 1);
        box.Controls.Add(_btBrowse, 2, 1);

        _btDefaultDoc.Dock = DockStyle.Fill;
        box.Controls.Add(new Label { Text = "Default document", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        box.Controls.Add(_btDefaultDoc, 1, 2);
        box.SetColumnSpan(_btDefaultDoc, 2);

        _useBarTender.CheckedChanged += (_, _) => UpdateBarTenderControlStates();
        _btCheck.Click += async (_, _) => await CheckBarTenderAsync();

        return box;
    }

    private void UpdateBarTenderControlStates()
    {
        var enabled = _useBarTender.Checked;
        _btFolder.Enabled = enabled;
        _btBrowse.Enabled = enabled;
        _btDefaultDoc.Enabled = enabled;
    }

    private void BrowseDocumentsFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Select folder containing BarTender (.btw) documents",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_btFolder.Text.Trim()) ? _btFolder.Text.Trim() : "",
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _btFolder.Text = dialog.SelectedPath;
            RefreshDocumentCombo(_btDefaultDoc.Text);
        }
    }

    private void RefreshDocumentCombo(string? preferredSelection)
    {
        var currentText = preferredSelection ?? "";
        _btDefaultDoc.Items.Clear();
        _btDefaultDoc.Items.Add("");

        var folder = _btFolder.Text.Trim();
        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
        {
            try
            {
                var names = Directory.GetFiles(folder, "*.btw", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase);
                foreach (var name in names)
                {
                    _btDefaultDoc.Items.Add(name!);
                }
            }
            catch
            {
                // ignore directory access errors while typing
            }
        }

        _btDefaultDoc.Text = currentText;
    }

    private async Task CheckBarTenderAsync()
    {
        if (_barTender is null)
        {
            MessageBox.Show(this, "BarTender engine is unavailable.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _btCheck.Enabled = false;
        var prevCursor = Cursor;
        Cursor = Cursors.WaitCursor;
        try
        {
            var folder = _btFolder.Text.Trim();
            var info = await _barTender.InspectAsync(folder);
            RefreshDocumentCombo(_btDefaultDoc.Text);

            var lines = new List<string>
            {
                $"BarTender SDK version: {(string.IsNullOrWhiteSpace(info.Version) ? "unknown" : info.Version)}",
            };

            if (string.IsNullOrWhiteSpace(folder))
            {
                lines.Add("Documents folder: (not set)");
            }
            else if (!Directory.Exists(folder))
            {
                lines.Add($"Documents folder does not exist: {folder}");
            }
            else if (info.Documents.Count == 0)
            {
                lines.Add($"No .btw documents found in {folder}.");
            }
            else
            {
                lines.Add("");
                lines.Add($"Documents ({info.Documents.Count}):");
                foreach (var doc in info.Documents)
                {
                    var sources = doc.DataSources.Count == 0
                        ? "(no named data sources)"
                        : string.Join(", ", doc.DataSources);
                    lines.Add($"- {doc.Name}: {sources}");
                }
            }

            MessageBox.Show(
                this,
                string.Join(Environment.NewLine, lines),
                "BarTender check",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                ex.Message,
                "BarTender check failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            Cursor = prevCursor;
            _btCheck.Enabled = true;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (DialogResult == DialogResult.OK)
        {
            if (!ValidatePrinters() || !ValidateBarTender())
            {
                e.Cancel = true;
                return;
            }

            Result.ServerUrl = _serverUrl.Text.Trim();
            Result.Token = _token.Text;
            Result.StationId = _stationId.Text.Trim();
            Result.StationName = _stationName.Text.Trim();
            Result.LocationId = _locationId.Text.Trim();
            Result.PreviewFolder = _previewFolder.Text.Trim();
            Result.PreviewOnly = _previewOnly.Checked;
            Result.UseTemplatePaperSettings = _useTemplatePaperSettings.Checked;
            Result.StartWithWindows = _startWithWindows.Checked;
            Result.BarTender = new BarTenderSettings
            {
                Enabled = _useBarTender.Checked,
                DocumentsFolder = _btFolder.Text.Trim(),
                DefaultDocument = _btDefaultDoc.Text.Trim(),
            };
        }
        base.OnFormClosing(e);
    }

    private bool ValidateBarTender()
    {
        if (!_useBarTender.Checked)
        {
            return true;
        }

        var folder = _btFolder.Text.Trim();
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            MessageBox.Show(
                this,
                "Select an existing folder containing BarTender (.btw) documents.",
                Text,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return false;
        }

        var defaultDoc = _btDefaultDoc.Text.Trim();
        if (!string.IsNullOrWhiteSpace(defaultDoc))
        {
            try
            {
                _ = BarTenderDocumentResolver.ResolveDocumentPath(folder, defaultDoc, null, null);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        return true;
    }

    private void AddPrinter()
    {
        var created = new NamedPrinter();
        using var form = new PrinterEditForm(created, UsedNames());
        if (form.ShowDialog(this) != DialogResult.OK) return;
        Result.Printers.Add(form.Result);
        RefreshPrinterList();
        SelectById(form.Result.Id);
    }

    private void EditSelected()
    {
        var printer = SelectedPrinter();
        if (printer is null) return;
        using var form = new PrinterEditForm(printer, UsedNames(printer.Id));
        if (form.ShowDialog(this) != DialogResult.OK) return;
        var index = Result.Printers.FindIndex(item => item.Id == printer.Id);
        if (index >= 0) Result.Printers[index] = form.Result;
        RefreshPrinterList();
        SelectById(form.Result.Id);
    }

    private void DeleteSelected()
    {
        var printer = SelectedPrinter();
        if (printer is null) return;
        Result.Printers.RemoveAll(item => item.Id == printer.Id);
        RefreshPrinterList();
    }

    private NamedPrinter? SelectedPrinter()
    {
        if (_printerList.SelectedItems.Count == 0) return null;
        var id = _printerList.SelectedItems[0].Tag as string;
        return Result.Printers.FirstOrDefault(item => item.Id == id);
    }

    private IReadOnlyCollection<string> UsedNames(string? exceptId = null)
        => Result.Printers
            .Where(item => exceptId is null || item.Id != exceptId)
            .Select(item => item.Name)
            .ToList();

    private void RefreshPrinterList()
    {
        _printerList.Items.Clear();
        foreach (var printer in Result.Printers)
        {
            var item = new ListViewItem(printer.Name)
            {
                Tag = printer.Id,
            };
            item.SubItems.Add(NamedPrinter.KindTitle(printer.Kind));
            item.SubItems.Add(printer.WindowsPrinter);
            item.SubItems.Add(printer.Dpi > 0 ? printer.Dpi.ToString() : "Auto");
            item.SubItems.Add(printer.Enabled ? "Yes" : "No");
            if (!printer.Enabled) item.ForeColor = SystemColors.GrayText;
            _printerList.Items.Add(item);
        }
    }

    private void SelectById(string id)
    {
        foreach (ListViewItem item in _printerList.Items)
        {
            item.Selected = item.Tag as string == id;
        }
    }

    private bool ValidatePrinters()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var printer in Result.Printers)
        {
            if (string.IsNullOrWhiteSpace(printer.Name)
                || !NamedPrinter.IsValidKind(printer.Kind)
                || string.IsNullOrWhiteSpace(printer.WindowsPrinter))
            {
                MessageBox.Show(
                    this,
                    "Each printer needs a name, type (label, receipt, or invoice), and a Windows printer.",
                    Text,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return false;
            }

            if (!names.Add(printer.Name.Trim()))
            {
                MessageBox.Show(this, "Printer names must be unique.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
        return true;
    }

    private static void AddRow(TableLayoutPanel layout, string label, Control control)
    {
        control.Dock = DockStyle.Fill;
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
        layout.Controls.Add(control);
    }
}
