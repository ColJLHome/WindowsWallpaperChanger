namespace WallpaperChanger;

internal sealed class SettingsForm : Form
{
    private readonly ListView folderList = new() { View = View.Details, FullRowSelect = true, MultiSelect = true, Dock = DockStyle.Fill, HideSelection = false };
    private readonly NumericUpDown interval = new() { Minimum = 10, Maximum = 604800, Width = 120, ThousandsSeparator = true };
    private readonly CheckBox recursive = new() { Text = "Include subfolders", AutoSize = true };
    private readonly Label status = new() { AutoSize = false, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(80, 92, 105), Padding = new Padding(0, 8, 0, 0) };
    private readonly Action<Settings> save;

    public SettingsForm(Settings settings, Action<Settings> save, Action change, Icon icon)
    {
        this.save = save;
        Text = "WallpaperChanger";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(700, 520);
        ClientSize = new Size(830, 570);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(248, 250, 252);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(28), ColumnCount = 1, RowCount = 8 };
        layout.RowStyles.Add(new(SizeType.Absolute, 42));
        layout.RowStyles.Add(new(SizeType.Absolute, 40));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 56));
        layout.RowStyles.Add(new(SizeType.Absolute, 42));
        layout.RowStyles.Add(new(SizeType.Absolute, 36));
        layout.RowStyles.Add(new(SizeType.Absolute, 62));
        layout.RowStyles.Add(new(SizeType.Absolute, 44));
        Controls.Add(layout);
        layout.Controls.Add(new Label { Text = "A fresh view. On every screen.", AutoSize = true, Font = new Font("Segoe UI", 19, FontStyle.Bold) }, 0, 0);
        layout.Controls.Add(new Label { Text = "Choose local folders or network locations to build your wallpaper collection.", AutoSize = true }, 0, 1);
        folderList.Columns.Add("Folder", 445);
        folderList.Columns.Add("Availability / images", 280);
        foreach (var folder in settings.Folders) folderList.Items.Add(new ListViewItem([folder, "Checking…"]));
        layout.Controls.Add(folderList, 0, 2);
        var folderButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 0), WrapContents = false };
        folderButtons.Controls.Add(Button("Browse…", Browse));
        folderButtons.Controls.Add(Button("Add network / path…", AddPath));
        folderButtons.Controls.Add(Button("Remove selected", () => { foreach (ListViewItem item in folderList.SelectedItems) folderList.Items.Remove(item); }));
        layout.Controls.Add(folderButtons, 0, 3);
        var timing = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 5, 0, 0) };
        timing.Controls.Add(new Label { Text = "Change wallpapers every", AutoSize = true, Padding = new Padding(0, 4, 5, 0) });
        interval.Value = settings.IntervalSeconds;
        timing.Controls.Add(interval);
        timing.Controls.Add(new Label { Text = "seconds (minimum 10)", AutoSize = true, Padding = new Padding(5, 4, 0, 0) });
        layout.Controls.Add(timing, 0, 4);
        recursive.Checked = settings.IncludeSubfolders;
        layout.Controls.Add(recursive, 0, 5);
        layout.Controls.Add(status, 0, 6);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.Add(Button("Save settings", Save));
        actions.Controls.Add(Button("Change now", change));
        actions.Controls.Add(Button("Hide to tray", Hide));
        layout.Controls.Add(actions, 0, 7);
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
    }

    private static Button Button(string text, Action click)
    {
        var button = new Button { Text = text, AutoSize = true, Padding = new Padding(8, 3, 8, 3), UseVisualStyleBackColor = true };
        button.Click += (_, _) => click();
        return button;
    }

    private void Browse()
    {
        using var dialog = new FolderBrowserDialog { Description = "Choose a wallpaper folder", UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) AddFolder(dialog.SelectedPath);
    }

    private void AddPath()
    {
        using var dialog = new Form { Text = "Add folder location", ClientSize = new Size(570, 145), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, Font = Font };
        var label = new Label { Text = @"Local path or network share, e.g. \\server\photos", AutoSize = true, Location = new Point(16, 15) };
        var input = new TextBox { Location = new Point(16, 44), Width = 538 };
        var add = new Button { Text = "Add folder", DialogResult = DialogResult.OK, Location = new Point(440, 92), Width = 114 };
        dialog.Controls.AddRange([label, input, add]);
        dialog.AcceptButton = add;
        if (dialog.ShowDialog(this) == DialogResult.OK) AddFolder(input.Text);
    }

    private void AddFolder(string path)
    {
        try
        {
            path = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Enter a full local path or UNC network path.");
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (folderList.Items.Cast<ListViewItem>().Any(item => string.Equals(item.Text, path, StringComparison.OrdinalIgnoreCase))) return;
            folderList.Items.Add(new ListViewItem([path, "Save to check availability"]));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { MessageBox.Show(this, ex.Message, "Invalid folder", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void Save()
    {
        try
        {
            save(new Settings { Folders = folderList.Items.Cast<ListViewItem>().Select(item => item.Text).ToList(), IntervalSeconds = (int)interval.Value, IncludeSubfolders = recursive.Checked });
            status.Text = "Settings saved. Checking folders…";
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save settings", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    public void UpdateStatus(string text, FolderResult[] folders)
    {
        if (IsDisposed) return;
        status.Text = text;
        foreach (ListViewItem item in folderList.Items)
        {
            var result = folders.FirstOrDefault(f => string.Equals(f.Path, item.Text, StringComparison.OrdinalIgnoreCase));
            if (result == null) continue;
            item.SubItems[1].Text = result.Available ? result.Detail : "Unavailable — " + result.Detail;
            item.ForeColor = result.Available ? Color.FromArgb(30, 95, 75) : Color.FromArgb(155, 95, 10);
            item.ToolTipText = result.Detail;
        }
    }
}
