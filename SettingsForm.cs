using System.Runtime.InteropServices;

namespace WallpaperChanger;

internal sealed class SettingsForm : Form
{
    private readonly ListView folderList = new() { View = View.Details, FullRowSelect = true, MultiSelect = true, Dock = DockStyle.Fill, HideSelection = false, ShowItemToolTips = true };
    private readonly NumericUpDown interval = new() { Minimum = 10, Maximum = 604800, Width = 120, ThousandsSeparator = true };
    private readonly NumericUpDown minimumWidth = new() { Name = "MinimumWidthPercent", Maximum = Settings.MaximumSizePercent, Width = 110, ThousandsSeparator = true };
    private readonly NumericUpDown minimumHeight = new() { Name = "MinimumHeightPercent", Maximum = Settings.MaximumSizePercent, Width = 110, ThousandsSeparator = true };
    private readonly NumericUpDown retentionDays = new() { Name = "MissingImageRetentionDays", AccessibleName = "Days to keep missing images in the catalog", Minimum = 1, Maximum = Settings.MaximumArchiveDays, Width = 110, ThousandsSeparator = true };
    private readonly CheckBox recursive = new() { Text = "Include subfolders", AutoSize = true };
    private readonly Label status = new() { AutoSize = true, Dock = DockStyle.Fill, ForeColor = SettingsAppearance.Muted, Margin = Padding.Empty };
    private readonly Label emptyState = new() { Text = "Your collection starts here.\nAdd a folder or a network location below.", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SettingsAppearance.Muted, BackColor = Color.White };
    private readonly Label sizeExample = SettingsAppearance.Copy("");
    private readonly Button removeFolders;
    private readonly Button folderDetails;
    private readonly LoginStartup loginStartup;
    private readonly Button loginButton;
    private readonly Action<Settings> save;

    public SettingsForm(Settings settings, Action<Settings> save, Action change, Icon icon, LoginStartup? loginStartup = null)
    {
        this.save = save;
        this.loginStartup = loginStartup ?? new LoginStartup();
        Text = "WallpaperChanger";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        MinimumSize = new Size(900, 800);
        ClientSize = new Size(1040, 800);
        Font = new Font("Segoe UI", 10);
        ForeColor = SettingsAppearance.Ink;
        BackColor = SettingsAppearance.Canvas;
        SuspendLayout();
        var layout = SettingsAppearance.Stack();
        layout.AutoSize = false;
        layout.Padding = new Padding(32, 24, 32, 24);
        Controls.Add(layout);

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 24) };
        header.RowStyles.Add(new(SizeType.Percent, 100));
        header.ColumnStyles.Add(new(SizeType.Percent, 100));
        header.ColumnStyles.Add(new(SizeType.Absolute, 270));
        var title = SettingsAppearance.Stack();
        title.Anchor = AnchorStyles.Left;
        title.Dock = DockStyle.None;
        SettingsAppearance.AddRow(title, SettingsAppearance.Heading("WallpaperChanger", 27));
        SettingsAppearance.AddRow(title, SettingsAppearance.Copy("A different view on every screen."));
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(new LandscapeIllustration { Dock = DockStyle.Fill, Height = 108, Margin = Padding.Empty }, 1, 0);
        SettingsAppearance.AddRow(layout, header, SizeType.Absolute, 112);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        body.RowStyles.Add(new(SizeType.Percent, 100));
        body.ColumnStyles.Add(new(SizeType.Percent, 100));
        body.ColumnStyles.Add(new(SizeType.Absolute, 28));
        body.ColumnStyles.Add(new(SizeType.Absolute, 300));
        SettingsAppearance.AddRow(layout, body, SizeType.Percent, 100);
        var collection = SettingsAppearance.Stack();
        collection.AutoSize = false;
        body.Controls.Add(collection, 0, 0);
        SettingsAppearance.AddRow(collection, SettingsAppearance.Heading("Your collection", 18));
        SettingsAppearance.AddRow(collection, SettingsAppearance.Copy("Local folders and network locations"));
        folderList.Columns.Add("Folder", 330);
        folderList.Columns.Add("Images / availability", 230);
        folderList.BackColor = Color.White;
        folderList.ForeColor = SettingsAppearance.Ink;
        folderList.BorderStyle = BorderStyle.None;
        folderList.Margin = Padding.Empty;
        foreach (var folder in settings.Folders) folderList.Items.Add(new ListViewItem([folder, "Checking…"]));
        var listSurface = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(1), Margin = new Padding(0, 0, 0, 12), MinimumSize = new Size(0, 150) };
        listSurface.Paint += (_, e) => { using var pen = new Pen(SettingsAppearance.Border); e.Graphics.DrawRectangle(pen, 0, 0, listSurface.Width - 1, listSurface.Height - 1); };
        listSurface.Controls.Add(folderList);
        listSurface.Controls.Add(emptyState);
        SettingsAppearance.AddRow(collection, listSurface, SizeType.Percent, 100);
        folderList.Resize += (_, _) =>
        {
            var available = folderList.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
            folderList.Columns[0].Width = Math.Max(140, available * 55 / 100);
            folderList.Columns[1].Width = -2;
        };
        var folderButtons = SettingsAppearance.Flow();
        folderButtons.Controls.Add(Button("Browse…", Browse));
        folderButtons.Controls.Add(Button("Add network / path…", AddPath));
        removeFolders = Button("Remove selected", () =>
        {
            foreach (ListViewItem item in folderList.SelectedItems) folderList.Items.Remove(item);
            UpdateCollectionState();
        });
        folderButtons.Controls.Add(removeFolders);
        folderDetails = Button("Folder details…", ShowFolderDetails);
        folderDetails.Name = "FolderDetails";
        folderButtons.Controls.Add(folderDetails);
        folderList.DoubleClick += (_, _) => ShowFolderDetails();
        SettingsAppearance.AddRow(collection, folderButtons);
        recursive.Checked = settings.IncludeSubfolders;
        recursive.Margin = new Padding(0, 12, 0, 0);
        SettingsAppearance.AddRow(collection, recursive);
        var retention = SettingsAppearance.Flow();
        retention.Margin = new Padding(0, 12, 0, 0);
        retention.Controls.Add(new Label { Text = "Keep missing images for", AutoSize = true, Margin = new Padding(0, 3, 8, 0) });
        retentionDays.Value = settings.MissingImageRetentionDays;
        retention.Controls.Add(retentionDays);
        retention.Controls.Add(new Label { Text = "days", AutoSize = true, Padding = new Padding(0, 3, 0, 0), ForeColor = SettingsAppearance.Muted });
        SettingsAppearance.AddRow(collection, retention);
        folderList.SelectedIndexChanged += (_, _) => UpdateCollectionState();
        UpdateCollectionState();

        var preferences = SettingsAppearance.Stack();
        preferences.Dock = DockStyle.Top;
        var preferencesViewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        preferencesViewport.Controls.Add(preferences);
        preferencesViewport.ClientSizeChanged += (_, _) =>
        {
            foreach (var label in preferences.Controls.OfType<Label>())
                label.MaximumSize = new Size(Math.Max(100, preferencesViewport.ClientSize.Width - 4), 0);
        };
        body.Controls.Add(preferencesViewport, 2, 0);
        SettingsAppearance.AddRow(preferences, SettingsAppearance.Heading("Rotation", 18));
        var timing = SettingsAppearance.Flow();
        timing.Controls.Add(new Label { Text = "Every", AutoSize = true, Margin = new Padding(0, 3, 8, 0) });
        interval.Value = settings.IntervalSeconds;
        interval.Name = "IntervalSeconds";
        interval.AccessibleName = "Wallpaper interval in seconds";
        interval.Margin = new Padding(0, 0, 8, 0);
        timing.Controls.Add(interval);
        timing.Controls.Add(new Label { Text = "seconds", AutoSize = true, Padding = new Padding(0, 3, 0, 0), ForeColor = SettingsAppearance.Muted });
        SettingsAppearance.AddRow(preferences, timing);
        var minimumInterval = SettingsAppearance.Copy("Minimum interval: 10 seconds");
        minimumInterval.Margin = new Padding(0, 8, 0, 20);
        SettingsAppearance.AddRow(preferences, minimumInterval);
        SettingsAppearance.AddRow(preferences, SettingsAppearance.Heading("Image size", 18));
        SettingsAppearance.AddRow(preferences, SettingsAppearance.Copy("Percentage of monitor resolution."));
        var dimensions = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 12) };
        dimensions.ColumnStyles.Add(new(SizeType.Percent, 50));
        dimensions.ColumnStyles.Add(new(SizeType.Percent, 50));
        dimensions.Controls.Add(new Label { Text = "Width (%)", AutoSize = true, Margin = new Padding(0, 0, 0, 6) }, 0, 0);
        dimensions.Controls.Add(new Label { Text = "Height (%)", AutoSize = true, Margin = new Padding(0, 0, 0, 6) }, 1, 0);
        minimumWidth.Value = Math.Clamp(settings.MinimumWidthPercent, 0, Settings.MaximumSizePercent);
        minimumHeight.Value = Math.Clamp(settings.MinimumHeightPercent, 0, Settings.MaximumSizePercent);
        minimumWidth.AccessibleName = "Minimum image width as percent of monitor";
        minimumHeight.AccessibleName = "Minimum image height as percent of monitor";
        minimumWidth.Margin = minimumHeight.Margin = Padding.Empty;
        dimensions.Controls.Add(minimumWidth, 0, 1);
        dimensions.Controls.Add(minimumHeight, 1, 1);
        SettingsAppearance.AddRow(preferences, dimensions);
        SettingsAppearance.AddRow(preferences, SettingsAppearance.Copy("100% = full resolution.\n0 = no minimum."));
        sizeExample.ForeColor = SettingsAppearance.Accent;
        sizeExample.Margin = new Padding(0, 4, 0, 18);
        SettingsAppearance.AddRow(preferences, sizeExample);
        SettingsAppearance.AddRow(preferences, SettingsAppearance.Copy("Smaller images skipped. Files kept."));
        minimumWidth.ValueChanged += (_, _) => UpdateSizeExample();
        minimumHeight.ValueChanged += (_, _) => UpdateSizeExample();
        UpdateSizeExample();

        var footer = SettingsAppearance.Stack();
        footer.Margin = new Padding(0, 24, 0, 0);
        SettingsAppearance.AddRow(footer, new Panel { Dock = DockStyle.Top, Height = 1, BackColor = SettingsAppearance.Border, Margin = new Padding(0, 0, 0, 12) });
        status.MinimumSize = new Size(0, 44);
        status.AccessibleName = "Wallpaper status";
        footer.SizeChanged += (_, _) => status.MaximumSize = new Size(Math.Max(100, footer.ClientSize.Width), 0);
        SettingsAppearance.AddRow(footer, status);
        var actions = SettingsAppearance.Flow();
        actions.FlowDirection = FlowDirection.RightToLeft;
        actions.Margin = new Padding(0, 12, 0, 0);
        var saveButton = Button("Save settings", Save, true);
        saveButton.Name = "SaveSettings";
        actions.Controls.Add(saveButton);
        actions.Controls.Add(Button("Change now", change));
        actions.Controls.Add(Button("Hide to tray", Hide));
        loginButton = Button("Run at login: Off", ToggleLoginStartup);
        loginButton.Name = "RunAtLogin";
        actions.Controls.Add(loginButton);
        UpdateLoginStartup();
        Activated += (_, _) => UpdateLoginStartup();
        SettingsAppearance.AddRow(footer, actions);
        SettingsAppearance.AddRow(layout, footer);
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        ResumeLayout(true);
    }

    private void UpdateLoginStartup()
    {
        try
        {
            var enabled = loginStartup.IsEnabled;
            loginButton.Text = enabled ? "Run at login: On" : "Run at login: Off";
            loginButton.AccessibleDescription = enabled
                ? "Click to stop starting WallpaperChanger automatically when you sign in."
                : "Click to start WallpaperChanger automatically when you sign in.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            loginButton.Text = "Run at login: Unknown";
            loginButton.AccessibleDescription = ex.Message;
        }
    }

    private void ToggleLoginStartup()
    {
        try
        {
            loginStartup.SetEnabled(!loginStartup.IsEnabled);
            UpdateLoginStartup();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, "Could not change login startup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            UpdateLoginStartup();
        }
    }

    private void UpdateCollectionState()
    {
        emptyState.Visible = folderList.Items.Count == 0;
        if (emptyState.Visible) emptyState.BringToFront();
        removeFolders.Enabled = folderList.SelectedItems.Count > 0;
        folderDetails.Enabled = folderList.SelectedItems.Count == 1 && folderList.SelectedItems[0].Tag is FolderResult;
    }

    private void ShowFolderDetails()
    {
        if (folderList.SelectedItems.Count != 1 || folderList.SelectedItems[0].Tag is not FolderResult result) return;
        using var dialog = CreateFolderDetailsDialog(result, Font);
        dialog.ShowDialog(this);
    }

    internal static Form CreateFolderDetailsDialog(FolderResult result, Font font)
    {
        var dialog = new Form
        {
            Text = "Folder details", ClientSize = new Size(800, 550), MinimumSize = new Size(640, 400),
            StartPosition = FormStartPosition.CenterParent, Font = font, AutoScaleMode = AutoScaleMode.Dpi,
            BackColor = SettingsAppearance.Canvas, ForeColor = SettingsAppearance.Ink, MinimizeBox = false, MaximizeBox = false
        };
        var content = SettingsAppearance.Stack();
        content.AutoSize = false;
        content.Padding = new Padding(24);
        dialog.Controls.Add(content);
        SettingsAppearance.AddRow(content, SettingsAppearance.Heading("Folder details", 18));
        var diagnostics = new TextBox
        {
            Name = "FolderDiagnosticText", Text = result.Diagnostics, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill,
            BackColor = Color.White, ForeColor = SettingsAppearance.Ink, Margin = new Padding(0, 4, 0, 16),
            AccessibleName = "Folder scan diagnostics"
        };
        SettingsAppearance.AddRow(content, diagnostics, SizeType.Percent, 100);
        var actions = SettingsAppearance.Flow();
        actions.FlowDirection = FlowDirection.RightToLeft;
        var close = Button("Close", () => { }, true);
        close.DialogResult = DialogResult.Cancel;
        actions.Controls.Add(close);
        actions.Controls.Add(Button("Copy details", () =>
        {
            try { Clipboard.SetText(diagnostics.Text); }
            catch (ExternalException) { MessageBox.Show(dialog, "The clipboard is busy. Select the diagnostic text and press Ctrl+C to copy it.", "Copy details"); }
        }));
        SettingsAppearance.AddRow(content, actions);
        dialog.CancelButton = close;
        dialog.Shown += (_, _) => { diagnostics.Select(0, 0); close.Focus(); };
        return dialog;
    }

    private void UpdateSizeExample()
    {
        var width = (int)Math.Ceiling(3840 * minimumWidth.Value / 100);
        var height = (int)Math.Ceiling(2160 * minimumHeight.Value / 100);
        sizeExample.Text = $"On a 4K screen:\n{width:N0} × {height:N0} px minimum";
        if (minimumWidth.Value == 0 || minimumHeight.Value == 0)
            sizeExample.Text = "Set both percentages to compare with a 4K screen.";
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    public void ShowInForeground()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        // Explicitly show the native window too: a process launched hidden can
        // suppress its first Show() even though WinForms considers it visible.
        ShowWindow(Handle, 5); // SW_SHOW preserves the current window size/state.
        BringToFront();
        Activate();
        SetForegroundWindow(Handle);
    }

    private static Button Button(string text, Action click, bool primary = false)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(0, 38), Padding = new Padding(12, 6, 12, 6),
            Margin = new Padding(0, 0, 8, 8), FlatStyle = FlatStyle.Flat,
            BackColor = primary ? SettingsAppearance.Accent : Color.White,
            ForeColor = primary ? Color.White : SettingsAppearance.Ink,
            UseVisualStyleBackColor = false, Cursor = Cursors.Hand
        };
        button.FlatAppearance.BorderColor = primary ? SettingsAppearance.Accent : SettingsAppearance.Border;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(28, 76, 99) : Color.FromArgb(225, 236, 241);
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(20, 62, 83) : Color.FromArgb(207, 225, 233);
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
        using var dialog = CreatePathDialog(Font);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            AddFolder(((TextBox)dialog.Controls.Find("FolderPath", true).Single()).Text);
    }

    internal static Form CreatePathDialog(Font font)
    {
        var dialog = new Form
        {
            Text = "Add folder location", ClientSize = new Size(610, 240),
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false, Font = font,
            BackColor = SettingsAppearance.Canvas, ForeColor = SettingsAppearance.Ink,
            AutoScaleMode = AutoScaleMode.Dpi
        };
        var content = SettingsAppearance.Stack();
        content.AutoSize = false;
        content.Padding = new Padding(24);
        dialog.Controls.Add(content);
        SettingsAppearance.AddRow(content, SettingsAppearance.Heading("Add a folder location", 18));
        var hint = SettingsAppearance.Copy(@"Enter a local path or a network share, e.g. \\server\photos");
        hint.MaximumSize = Size.Empty;
        SettingsAppearance.AddRow(content, hint);
        var input = new TextBox { Name = "FolderPath", Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 18), AccessibleName = "Local folder or network path" };
        SettingsAppearance.AddRow(content, input);
        var actions = SettingsAppearance.Flow();
        actions.FlowDirection = FlowDirection.RightToLeft;
        var add = Button("Add folder", () => { }, true);
        add.DialogResult = DialogResult.OK;
        var cancel = Button("Cancel", () => { });
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.Add(add);
        actions.Controls.Add(cancel);
        SettingsAppearance.AddRow(content, actions);
        dialog.AcceptButton = add;
        dialog.CancelButton = cancel;
        dialog.Shown += (_, _) => input.Focus();
        return dialog;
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
            UpdateCollectionState();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { MessageBox.Show(this, ex.Message, "Invalid folder", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void Save()
    {
        try
        {
            save(new Settings
            {
                Folders = folderList.Items.Cast<ListViewItem>().Select(item => item.Text).ToList(),
                IntervalSeconds = (int)interval.Value,
                IncludeSubfolders = recursive.Checked,
                MinimumWidthPercent = (int)minimumWidth.Value,
                MinimumHeightPercent = (int)minimumHeight.Value,
                MissingImageRetentionDays = (int)retentionDays.Value
            });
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
            item.Tag = result;
            item.SubItems[1].Text = result.IsScanning ? result.Detail : result.Available ? result.Detail : "Unavailable — " + result.Detail;
            item.ForeColor = result.HasWarnings || (!result.Available && !result.IsScanning) ? Color.FromArgb(155, 95, 10)
                : result.IsScanning ? SettingsAppearance.Muted : Color.FromArgb(30, 95, 75);
            item.ToolTipText = item.Text + Environment.NewLine + result.Detail;
        }
        UpdateCollectionState();
    }
}
