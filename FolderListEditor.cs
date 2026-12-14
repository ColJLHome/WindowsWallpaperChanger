namespace WallpaperChanger;

// A ticked list of folders with Add, Remove and Folder details buttons. Used
// for the desktop collection and, separately, for the lock screen collection.
internal sealed class FolderListEditor
{
    private const string FolderOffText = "Off — not used for wallpapers";
    private readonly ListView list;
    private readonly Label emptyState;
    private readonly Button remove;
    private readonly Button details;
    private readonly Control owner;
    private bool suppressDoubleClickCheck;

    // The Add, Remove and Folder details row, for pages that add their own buttons.
    public FlowLayoutPanel Buttons { get; }

    // Ticking or unticking a saved folder applies straight away, without Save settings.
    public Action<string, bool>? EnabledChanged { get; set; }

    public FolderListEditor(TableLayoutPanel page, Control owner, string name, IEnumerable<string> folders, IEnumerable<string> disabled,
        string emptyText, string addName = "", string detailsName = "")
    {
        this.owner = owner;
        list = new() { View = View.Details, FullRowSelect = true, MultiSelect = true, CheckBoxes = true, Name = name, Dock = DockStyle.Fill, HideSelection = false, ShowItemToolTips = true };
        emptyState = new() { Text = emptyText, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SettingsAppearance.Muted, BackColor = SettingsAppearance.Sunken };
        list.Columns.Add("Folder", 330);
        list.Columns.Add("Images / availability", 230);
        list.BackColor = SettingsAppearance.Sunken;
        list.ForeColor = SettingsAppearance.Ink;
        list.BorderStyle = BorderStyle.None;
        list.Margin = Padding.Empty;
        foreach (var folder in folders)
        {
            var enabled = !disabled.Contains(folder, StringComparer.OrdinalIgnoreCase);
            list.Items.Add(new ListViewItem([folder, enabled ? "Checking…" : FolderOffText]) { Checked = enabled, ToolTipText = folder });
        }
        // A double-click on the row opens details; only a click on the tickbox itself should toggle it.
        list.MouseDown += (_, e) => suppressDoubleClickCheck = e.Clicks > 1 && list.HitTest(e.Location).Location != ListViewHitTestLocations.StateImage;
        list.MouseUp += (_, _) => suppressDoubleClickCheck = false;
        list.ItemCheck += (_, e) => { if (suppressDoubleClickCheck) e.NewValue = e.CurrentValue; };
        list.ItemChecked += (_, e) =>
        {
            ShowFolderState(e.Item);
            UpdateState();
            list.Invalidate();
            EnabledChanged?.Invoke(e.Item.Text, e.Item.Checked);
        };
        var surface = new Panel { Dock = DockStyle.Fill, BackColor = SettingsAppearance.Sunken, Padding = new Padding(1), Margin = new Padding(0, 0, 0, 12), MinimumSize = new Size(0, 150) };
        surface.Paint += (_, e) => { using var pen = new Pen(SettingsAppearance.Border); e.Graphics.DrawRectangle(pen, 0, 0, surface.Width - 1, surface.Height - 1); };
        surface.Controls.Add(list);
        surface.Controls.Add(emptyState);
        SettingsAppearance.AddRow(page, surface, SizeType.Percent, 100);
        list.Resize += (_, _) =>
        {
            var available = list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
            list.Columns[0].Width = Math.Max(140, available * 55 / 100);
            list.Columns[1].Width = -2;
        };
        var buttons = Buttons = SettingsAppearance.Flow();
        var add = SettingsAppearance.Button("Add folder…", AddPath);
        add.Name = addName;
        buttons.Controls.Add(add);
        remove = SettingsAppearance.Button("Remove", () =>
        {
            foreach (ListViewItem item in list.SelectedItems) list.Items.Remove(item);
            UpdateState();
        });
        remove.AccessibleName = "Remove selected folders";
        buttons.Controls.Add(remove);
        details = SettingsAppearance.Button("Folder details…", ShowDetails);
        details.Name = detailsName;
        buttons.Controls.Add(details);
        list.DoubleClick += (_, _) => ShowDetails();
        SettingsAppearance.AddRow(page, buttons);
        list.SelectedIndexChanged += (_, _) => UpdateState();
        UpdateState();
    }

    public List<string> Folders => list.Items.Cast<ListViewItem>().Select(item => item.Text).ToList();
    public List<string> DisabledFolders => list.Items.Cast<ListViewItem>().Where(item => !item.Checked).Select(item => item.Text).ToList();

    private void UpdateState()
    {
        emptyState.Visible = list.Items.Count == 0;
        if (emptyState.Visible) emptyState.BringToFront();
        remove.Enabled = list.SelectedItems.Count > 0;
        details.Enabled = list.SelectedItems.Count == 1 && list.SelectedItems[0].Tag is FolderResult;
    }

    private void ShowDetails()
    {
        if (list.SelectedItems.Count != 1 || list.SelectedItems[0].Tag is not FolderResult result) return;
        using var dialog = SettingsForm.CreateFolderDetailsDialog(result, owner.Font);
        dialog.ShowDialog(owner);
    }

    private void AddPath()
    {
        using var dialog = SettingsForm.CreatePathDialog(owner.Font, Folders);
        if (dialog.ShowDialog(owner) == DialogResult.OK) AddFolder(FolderPickerDialog.SelectedPath(dialog));
    }

    private void AddFolder(string path)
    {
        try
        {
            path = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Enter a full local path or UNC network path.");
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (list.Items.Cast<ListViewItem>().Any(item => string.Equals(item.Text, path, StringComparison.OrdinalIgnoreCase))) return;
            list.Items.Add(new ListViewItem([path, "Save to check availability"]) { Checked = true, ToolTipText = path });
            UpdateState();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { MessageBox.Show(owner, ex.Message, "Invalid folder", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    public void UpdateStatus(FolderResult[] folders)
    {
        foreach (ListViewItem item in list.Items)
        {
            var result = folders.FirstOrDefault(f => string.Equals(f.Path, item.Text, StringComparison.OrdinalIgnoreCase));
            if (result != null) item.Tag = result;
            ShowFolderState(item);
        }
        UpdateState();
    }

    // Unticked folders keep their last scan result so ticking them again restores it.
    private void ShowFolderState(ListViewItem item)
    {
        if (!item.Checked)
        {
            item.SubItems[1].Text = FolderOffText;
            item.ForeColor = SettingsAppearance.Muted;
            item.ToolTipText = item.Text + Environment.NewLine + "Unticked, so its images are not used. Tick it to use them again.";
        }
        else if (item.Tag is FolderResult result)
        {
            item.SubItems[1].Text = result.IsScanning ? result.Detail : result.Available ? result.Detail : "Unavailable — " + result.Detail;
            item.ForeColor = result.HasWarnings || (!result.Available && !result.IsScanning) ? SettingsAppearance.Warn
                : result.IsScanning ? SettingsAppearance.Muted : SettingsAppearance.Good;
            item.ToolTipText = item.Text + Environment.NewLine + result.Detail;
        }
        else if (item.SubItems[1].Text == FolderOffText)
        {
            item.SubItems[1].Text = "Checking…";
            item.ForeColor = list.ForeColor;
            item.ToolTipText = item.Text;
        }
    }
}
