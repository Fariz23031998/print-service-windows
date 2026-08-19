using PrintService.Config;
using PrintService.Printing;

namespace PrintService.Tray;

public sealed class PrinterEditForm : Form
{
    private readonly TextBox _name = new();
    private readonly ComboBox _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _windowsPrinter = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly CheckBox _enabled = new() { Text = "Enabled", Checked = true };

    public NamedPrinter Result { get; }

    public PrinterEditForm(NamedPrinter current, IReadOnlyCollection<string> usedNames)
    {
        Result = current.Clone();
        Text = string.IsNullOrWhiteSpace(current.Name) ? "Add printer" : "Edit printer";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(440, 260);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            Padding = new Padding(12),
            AutoSize = true,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        AddRow(layout, "Name", _name);
        AddRow(layout, "Type", _kind);
        AddRow(layout, "Windows printer", _windowsPrinter);
        layout.Controls.Add(new Label { Text = "", AutoSize = true });
        layout.Controls.Add(_enabled);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(12),
            AutoSize = true,
        };
        var save = new Button { Text = "Save", DialogResult = DialogResult.None, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        save.Click += (_, _) =>
        {
            if (!TryApply(usedNames)) return;
            DialogResult = DialogResult.OK;
            Close();
        };
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        AcceptButton = save;
        CancelButton = cancel;

        Controls.Add(layout);
        Controls.Add(buttons);

        foreach (var kind in new[] { "label", "receipt", "invoice" })
        {
            _kind.Items.Add(new KindItem(kind, NamedPrinter.KindTitle(kind)));
        }

        var printers = new List<string> { "" };
        printers.AddRange(WindowsPrinter.InstalledNames());
        _windowsPrinter.Items.AddRange(printers.Cast<object>().ToArray());

        _name.Text = current.Name;
        SelectKind(current.Kind);
        _windowsPrinter.Text = current.WindowsPrinter;
        _enabled.Checked = current.Enabled;
    }

    private bool TryApply(IReadOnlyCollection<string> usedNames)
    {
        var name = _name.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show(this, "Enter a printer name.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        if (usedNames.Any(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, "A printer with this name already exists.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        var kind = (_kind.SelectedItem as KindItem)?.Value ?? NamedPrinter.NormalizeKind(_kind.Text);
        if (!NamedPrinter.IsValidKind(kind))
        {
            MessageBox.Show(this, "Select a printer type: label, receipt, or invoice.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        var windows = _windowsPrinter.Text.Trim();
        if (string.IsNullOrWhiteSpace(windows))
        {
            MessageBox.Show(this, "Select a Windows printer.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        Result.Name = name;
        Result.Kind = kind;
        Result.WindowsPrinter = windows;
        Result.Enabled = _enabled.Checked;
        if (string.IsNullOrWhiteSpace(Result.Id))
        {
            Result.Id = Guid.NewGuid().ToString("N");
        }
        return true;
    }

    private void SelectKind(string kind)
    {
        var normalized = NamedPrinter.NormalizeKind(kind);
        for (var i = 0; i < _kind.Items.Count; i++)
        {
            if (_kind.Items[i] is KindItem item && item.Value == normalized)
            {
                _kind.SelectedIndex = i;
                return;
            }
        }
        _kind.SelectedIndex = 0;
    }

    private static void AddRow(TableLayoutPanel layout, string label, Control control)
    {
        control.Dock = DockStyle.Fill;
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
        layout.Controls.Add(control);
    }

    private sealed class KindItem(string value, string title)
    {
        public string Value { get; } = value;
        public override string ToString() => title;
    }
}
