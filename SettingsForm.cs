using System.Runtime.InteropServices;

namespace WallpaperChanger;

internal sealed class SettingsForm : Form
{
    private sealed record TrayActionOption(TrayClickAction Action, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record AccentOption(AccentColourMode Mode, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly ListView folderList = new() { View = View.Details, FullRowSelect = true, MultiSelect = true, CheckBoxes = true, Name = "FolderList", Dock = DockStyle.Fill, HideSelection = false, ShowItemToolTips = true };
    private readonly NumericUpDown interval = new() { Minimum = 10, Maximum = 604800, Width = 120, ThousandsSeparator = true };
    private readonly NumericUpDown minimumWidth = new() { Name = "MinimumWidthPercent", Maximum = Settings.MaximumSizePercent, Width = 110, ThousandsSeparator = true };
    private readonly NumericUpDown minimumHeight = new() { Name = "MinimumHeightPercent", Maximum = Settings.MaximumSizePercent, Width = 110, ThousandsSeparator = true };
    private readonly NumericUpDown retentionDays = new() { Name = "MissingImageRetentionDays", AccessibleName = "Days to keep missing images in the catalog", Minimum = 1, Maximum = Settings.MaximumArchiveDays, Width = 110, ThousandsSeparator = true };
    private readonly CheckBox recursive = new() { Text = "Include subfolders", AutoSize = true };
    private readonly CheckBox skipThumbnails = new() { Text = "Skip .imageviewer-thumbnails folders", AutoSize = true, Name = nameof(Settings.SkipThumbnailFolders) };
    private readonly CheckBox waitForIdle = new() { Name = nameof(Settings.WaitForIdleInput), AutoSize = true };
    private readonly NumericUpDown idleSeconds = new()
    {
        Name = nameof(Settings.IdleSeconds), AccessibleName = "Seconds without keyboard or mouse input before changing wallpaper",
        Minimum = InputIdle.MinimumSeconds, Maximum = InputIdle.MaximumSeconds, Width = 100, ThousandsSeparator = true
    };
    private readonly ComboBox traySingleClick;
    private readonly ComboBox trayDoubleClick;
    private readonly CheckBox minimizeToTray = new() { Name = nameof(Settings.MinimizeToTray), Text = "Minimize to system tray", AutoSize = true };
    private bool minimizeToTrayEnabled;
    private readonly ComboBox accentColour = new()
    {
        Name = nameof(Settings.AccentColour), AccessibleName = "Windows accent colour", DropDownStyle = ComboBoxStyle.DropDownList,
        Anchor = AnchorStyles.Left, Width = 280, Margin = new Padding(0)
    };
    private readonly Label status = new() { AutoSize = true, Dock = DockStyle.Fill, ForeColor = SettingsAppearance.Muted, Margin = Padding.Empty };
    private readonly Label emptyState = new() { Text = "Your collection starts here.\nAdd a folder or a network location below.", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SettingsAppearance.Muted, BackColor = SettingsAppearance.Sunken };
    private readonly Label sizeExample = SettingsAppearance.Copy("");
    private readonly NowShowingPanel nowShowing = new();
    private int wallpaperVersion;
    private const string FolderOffText = "Off — not used for wallpapers";
    private bool suppressDoubleClickCheck;
    private readonly Button removeFolders;
    private readonly Button folderDetails;
    private readonly LoginStartup loginStartup;
    private readonly Button loginButton;
    private readonly Action<Settings> save;

    public SettingsForm(Settings settings, Action<Settings> save, Action change, Icon icon, LoginStartup? loginStartup = null)
    {
        this.save = save;
        this.loginStartup = loginStartup ?? new LoginStartup();
        minimizeToTrayEnabled = minimizeToTray.Checked = settings.MinimizeToTray;
        Text = "WallpaperChanger";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        MinimumSize = new Size(760, 790);
        ClientSize = new Size(860, 790);
        Font = new Font("Segoe UI", 10);
        ForeColor = SettingsAppearance.Ink;
        BackColor = SettingsAppearance.Canvas;
        SuspendLayout();
        var layout = SettingsAppearance.Stack();
        layout.AutoSize = false;
        layout.Padding = new Padding(32, 20, 32, 20);
        Controls.Add(layout);

        nowShowing.Dock = DockStyle.Fill;
        Resize += (_, _) => nowShowing.UpdateClock();
        nowShowing.Margin = new Padding(0, 0, 0, 10);
        nowShowing.AutoSize = true;
        SettingsAppearance.AddRow(layout, nowShowing);

        var tabs = new ThemedTabControl { Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = "Settings pages" };
        SettingsAppearance.AddRow(layout, tabs, SizeType.Percent, 100);
        var collection = AddSettingsPage(tabs, "File locations");
        var imageSize = AddSettingsPage(tabs, "Image size");
        var rotation = AddSettingsPage(tabs, "Rotation");
        var systemTray = AddSettingsPage(tabs, "System tray");
        var accentPage = AddSettingsPage(tabs, "Accent colour");
        folderList.Columns.Add("Folder", 330);
        folderList.Columns.Add("Images / availability", 230);
        folderList.BackColor = SettingsAppearance.Sunken;
        folderList.ForeColor = SettingsAppearance.Ink;
        folderList.BorderStyle = BorderStyle.None;
        folderList.Margin = Padding.Empty;
        foreach (var folder in settings.Folders)
        {
            var enabled = !settings.DisabledFolders.Contains(folder, StringComparer.OrdinalIgnoreCase);
            folderList.Items.Add(new ListViewItem([folder, enabled ? "Checking…" : FolderOffText]) { Checked = enabled, ToolTipText = folder });
        }
        // A double-click on the row opens details; only a click on the tickbox itself should toggle it.
        folderList.MouseDown += (_, e) => suppressDoubleClickCheck = e.Clicks > 1 && folderList.HitTest(e.Location).Location != ListViewHitTestLocations.StateImage;
        folderList.MouseUp += (_, _) => suppressDoubleClickCheck = false;
        folderList.ItemCheck += (_, e) => { if (suppressDoubleClickCheck) e.NewValue = e.CurrentValue; };
        folderList.ItemChecked += (_, e) =>
        {
            ShowFolderState(e.Item);
            UpdateCollectionState();
            folderList.Invalidate();
            FolderEnabledChanged?.Invoke(e.Item.Text, e.Item.Checked);
        };
        var listSurface = new Panel { Dock = DockStyle.Fill, BackColor = SettingsAppearance.Sunken, Padding = new Padding(1), Margin = new Padding(0, 0, 0, 12), MinimumSize = new Size(0, 150) };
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
        var addFolder = Button("Add folder…", AddPath);
        addFolder.Name = "AddFolderLocation";
        folderButtons.Controls.Add(addFolder);
        removeFolders = Button("Remove", () =>
        {
            foreach (ListViewItem item in folderList.SelectedItems) folderList.Items.Remove(item);
            UpdateCollectionState();
        });
        removeFolders.AccessibleName = "Remove selected folders";
        folderButtons.Controls.Add(removeFolders);
        folderDetails = Button("Folder details…", ShowFolderDetails);
        folderDetails.Name = "FolderDetails";
        folderButtons.Controls.Add(folderDetails);
        folderList.DoubleClick += (_, _) => ShowFolderDetails();
        SettingsAppearance.AddRow(collection, folderButtons);
        recursive.Checked = settings.IncludeSubfolders;
        var subfolders = SettingsAppearance.Flow();
        subfolders.Margin = new Padding(0, 12, 0, 0);
        skipThumbnails.Checked = settings.SkipThumbnailFolders;
        skipThumbnails.Enabled = recursive.Checked;
        recursive.CheckedChanged += (_, _) => skipThumbnails.Enabled = recursive.Checked;
        subfolders.Controls.Add(recursive);
        subfolders.Controls.Add(skipThumbnails);
        SettingsAppearance.AddRow(collection, subfolders);
        var retention = SettingsAppearance.Flow();
        retention.Margin = new Padding(0, 12, 0, 0);
        retention.Controls.Add(new Label { Text = "Keep missing images for", AutoSize = true, Margin = new Padding(0, 3, 8, 0) });
        retentionDays.Value = settings.MissingImageRetentionDays;
        retention.Controls.Add(retentionDays);
        retention.Controls.Add(new Label { Text = "days", AutoSize = true, Padding = new Padding(0, 3, 0, 0), ForeColor = SettingsAppearance.Muted });
        SettingsAppearance.AddRow(collection, retention);
        folderList.SelectedIndexChanged += (_, _) => UpdateCollectionState();
        UpdateCollectionState();

        SettingsAppearance.AddRow(imageSize, SettingsAppearance.Copy("Relative to the monitor, after shrinking larger images to fit."));
        var dimensions = new TableLayoutPanel { Anchor = AnchorStyles.Left, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Margin = new Padding(0, 0, 0, 12) };
        dimensions.Controls.Add(new Label { Text = "Width (%)", AutoSize = true, Margin = new Padding(0, 0, 0, 6) }, 0, 0);
        dimensions.Controls.Add(new Label { Text = "Height (%)", AutoSize = true, Margin = new Padding(0, 0, 0, 6) }, 1, 0);
        minimumWidth.Value = Math.Clamp(settings.MinimumWidthPercent, 0, Settings.MaximumSizePercent);
        minimumHeight.Value = Math.Clamp(settings.MinimumHeightPercent, 0, Settings.MaximumSizePercent);
        minimumWidth.AccessibleName = "Minimum image width as percent of monitor";
        minimumHeight.AccessibleName = "Minimum image height as percent of monitor";
        minimumWidth.Margin = new Padding(0, 0, 20, 0);
        minimumHeight.Margin = Padding.Empty;
        dimensions.Controls.Add(minimumWidth, 0, 1);
        dimensions.Controls.Add(minimumHeight, 1, 1);
        SettingsAppearance.AddRow(imageSize, dimensions);
        var sizeHint = SettingsAppearance.Copy("Use 100% for full resolution or 0 for no minimum.");
        sizeHint.MaximumSize = new Size(460, 0);
        SettingsAppearance.AddRow(imageSize, sizeHint);
        sizeExample.ForeColor = SettingsAppearance.AccentText;
        sizeExample.MaximumSize = new Size(460, 0);
        sizeExample.Margin = new Padding(0, 4, 0, 22);
        SettingsAppearance.AddRow(imageSize, sizeExample);
        minimumWidth.ValueChanged += (_, _) => UpdateSizeExample();
        minimumHeight.ValueChanged += (_, _) => UpdateSizeExample();
        UpdateSizeExample();

        SettingsAppearance.AddRow(rotation, new Label { Text = "Change wallpapers", AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
        var timing = SettingsAppearance.Flow();
        timing.Controls.Add(new Label { Text = "Every", AutoSize = true, Margin = new Padding(0, 3, 8, 0) });
        interval.Value = settings.IntervalSeconds;
        interval.Name = "IntervalSeconds";
        interval.AccessibleName = "Wallpaper interval in seconds";
        interval.Margin = new Padding(0, 0, 8, 0);
        timing.Controls.Add(interval);
        timing.Controls.Add(new Label { Text = "seconds", AutoSize = true, Padding = new Padding(0, 3, 0, 0), ForeColor = SettingsAppearance.Muted });
        SettingsAppearance.AddRow(rotation, timing);
        var minimumInterval = SettingsAppearance.Copy("Minimum interval is 10 seconds.");
        minimumInterval.Margin = new Padding(0, 8, 0, 0);
        SettingsAppearance.AddRow(rotation, minimumInterval);
        var idleRow = SettingsAppearance.Flow();
        idleRow.Margin = new Padding(0, 20, 0, 0);
        waitForIdle.Text = "Wait until there has been no keyboard or mouse input for";
        waitForIdle.Checked = settings.WaitForIdleInput;
        waitForIdle.Margin = new Padding(0, 3, 8, 0);
        idleRow.Controls.Add(waitForIdle);
        idleSeconds.Value = Math.Clamp(settings.IdleSeconds, InputIdle.MinimumSeconds, InputIdle.MaximumSeconds);
        idleSeconds.Margin = new Padding(0, 0, 8, 0);
        idleSeconds.Enabled = waitForIdle.Checked;
        waitForIdle.CheckedChanged += (_, _) => idleSeconds.Enabled = waitForIdle.Checked;
        idleRow.Controls.Add(idleSeconds);
        idleRow.Controls.Add(new Label { Text = "seconds", AutoSize = true, Padding = new Padding(0, 3, 0, 0), ForeColor = SettingsAppearance.Muted });
        SettingsAppearance.AddRow(rotation, idleRow);
        var idleHelp = SettingsAppearance.Copy("Stops the wallpaper changing while you are working. Changes you ask for, such as Change now, always happen straight away.");
        idleHelp.Margin = new Padding(24, 4, 0, 0);
        idleHelp.MaximumSize = new Size(520, 0);
        SettingsAppearance.AddRow(rotation, idleHelp);
        SettingsAppearance.AddRow(accentPage, new Label { Text = "Windows accent colour", AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
        AccentOption[] accentOptions =
        [
            new(AccentColourMode.FollowWallpaper, "Change with every wallpaper"),
            new(AccentColourMode.UpdateHourly, "Change at most once an hour"),
            new(AccentColourMode.KeepFixed, "Keep the current colour")
        ];
        accentColour.Items.AddRange(accentOptions);
        accentColour.SelectedItem = accentOptions.Single(option => option.Mode == settings.AccentColour);
        SettingsAppearance.AddRow(accentPage, accentColour);
        var accentHelp = SettingsAppearance.Copy("Applies when Windows picks its accent colour from your wallpaper. Each new colour makes Windows redraw every open window, which uses far more CPU than changing the wallpaper itself. \"Change with every wallpaper\" is Windows' usual behaviour; the other choices restore it when you switch back.");
        accentHelp.Margin = new Padding(0, 12, 0, 0);
        accentHelp.MaximumSize = new Size(560, 0);
        SettingsAppearance.AddRow(accentPage, accentHelp);

        traySingleClick = AddTrayAction(systemTray, "Single-click", nameof(Settings.TraySingleClick), settings.TraySingleClick);
        trayDoubleClick = AddTrayAction(systemTray, "Double-click", nameof(Settings.TrayDoubleClick), settings.TrayDoubleClick);
        minimizeToTray.Margin = new Padding(0, 8, 0, 16);
        SettingsAppearance.AddRow(systemTray, minimizeToTray);
        loginButton = Button("Run at login: Off", ToggleLoginStartup);
        loginButton.Name = "RunAtLogin";
        SettingsAppearance.AddRow(systemTray, loginButton);
        UpdateLoginStartup();
        Activated += (_, _) => UpdateLoginStartup();

        var footer = SettingsAppearance.Stack();
        footer.Margin = new Padding(0, 14, 0, 0);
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
        SettingsAppearance.AddRow(footer, actions);
        SettingsAppearance.AddRow(layout, footer);
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        SettingsAppearance.Apply(this);
        ResumeLayout(true);
    }

    private static TableLayoutPanel AddSettingsPage(TabControl tabs, string title)
    {
        var page = new TabPage(title) { BackColor = SettingsAppearance.Canvas, ForeColor = SettingsAppearance.Ink };
        var content = SettingsAppearance.Stack();
        content.AutoSize = false;
        content.Padding = new Padding(0, 16, 0, 4);
        page.Controls.Add(content);
        tabs.TabPages.Add(page);
        return content;
    }

    private static ComboBox AddTrayAction(TableLayoutPanel preferences, string label, string name, TrayClickAction action)
    {
        SettingsAppearance.AddRow(preferences, new Label { Text = label, AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
        var combo = new ComboBox
        {
            Name = name, AccessibleName = $"Tray icon {label.ToLowerInvariant()}", DropDownStyle = ComboBoxStyle.DropDownList,
            Anchor = AnchorStyles.Left, Width = 240, Margin = new Padding(0, 0, 0, 12)
        };
        TrayActionOption[] options =
        [
            new(TrayClickAction.ChangeWallpapers, "Change wallpapers"),
            new(TrayClickAction.OpenSettings, "Open settings"),
            new(TrayClickAction.DoNothing, "Do nothing")
        ];
        combo.Items.AddRange(options);
        combo.SelectedItem = options.Single(option => option.Action == action);
        SettingsAppearance.AddRow(preferences, combo);
        return combo;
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
            BackColor = SettingsAppearance.Sunken, ForeColor = SettingsAppearance.Ink, Margin = new Padding(0, 4, 0, 16),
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
        SettingsAppearance.Apply(dialog);
        diagnostics.BackColor = SettingsAppearance.Sunken;
        return dialog;
    }

    // Ticking or unticking a saved folder applies straight away, without Save settings.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Action<string, bool>? FolderEnabledChanged { get; set; }

    // The tray app supplies when the next change is due, for the countdown bar.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<(DateTime NextUtc, TimeSpan Interval)>? Schedule
    {
        get => nowShowing.Schedule;
        set => nowShowing.Schedule = value;
    }

    // Shows each monitor's current wallpaper and tints the window from the first one.
    // Raised with monitor IDs in left-to-right order when the thumbnails are dragged.
    public event Action<IReadOnlyList<string>>? MonitorsRearranged
    {
        add => nowShowing.Rearranged += value;
        remove => nowShowing.Rearranged -= value;
    }

    // Raised when the delete button on a current wallpaper's thumbnail is clicked.
    public event Action<NowShowingItem>? WallpaperDeleteRequested
    {
        add => nowShowing.DeleteRequested += value;
        remove => nowShowing.DeleteRequested -= value;
    }

    public async void ShowWallpapers(IReadOnlyList<NowShowingItem> shown)
    {
        if (IsDisposed || shown.SequenceEqual(nowShowing.Items)) return;
        var version = ++wallpaperVersion;
        LoadingWallpapers = true;
        nowShowing.SetItems(shown);
        for (var i = 0; i < shown.Count; i++)
        {
            var item = shown[i];
            if (nowShowing.HasImage(item)) continue;
            Bitmap? image = null;
            Color? tint = null;
            try
            {
                image = await Task.Run(() => CurrentWallpapersForm.LoadThumbnail(item.LocalPreview ?? item.Path, 400, 240));
                if (i == 0) tint = await Task.Run(() => SettingsAppearance.DominantColour(image));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or ExternalException) { }
            if (IsDisposed || version != wallpaperVersion) { image?.Dispose(); return; }
            nowShowing.SetImage(item, image);
            if (tint is { } colour) ApplyTint(colour);
        }
        LoadingWallpapers = false;
    }

    internal bool LoadingWallpapers { get; private set; }

    private void ApplyTint(Color colour)
    {
        SettingsAppearance.SetTint(colour);
        sizeExample.ForeColor = SettingsAppearance.AccentText;
        Invalidate(true);
    }

    private void UpdateSizeExample()
    {
        var width = (int)Math.Ceiling(3840 * minimumWidth.Value / 100);
        var height = (int)Math.Ceiling(2160 * minimumHeight.Value / 100);
        sizeExample.Text = $"On a 4K screen: {width:N0} × {height:N0} px minimum";
        if (minimumWidth.Value == 0 || minimumHeight.Value == 0)
            sizeExample.Text = "Set both percentages to compare with a 4K screen.";
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    protected override void WndProc(ref Message message)
    {
        const int WmSysCommand = 0x0112;
        const int ScMinimize = 0xF020;
        if (minimizeToTrayEnabled && message.Msg == WmSysCommand && (message.WParam.ToInt64() & 0xFFF0) == ScMinimize)
        {
            Hide();
            message.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref message);
    }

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

    private static Button Button(string text, Action click, bool primary = false) => SettingsAppearance.Button(text, click, primary);

    private void AddPath()
    {
        using var dialog = CreatePathDialog(Font, folderList.Items.Cast<ListViewItem>().Select(item => item.Text));
        if (dialog.ShowDialog(this) == DialogResult.OK) AddFolder(FolderPickerDialog.SelectedPath(dialog));
    }

    internal static Form CreatePathDialog(Font font, IEnumerable<string>? existingFolders = null) => FolderPickerDialog.Create(font, existingFolders ?? []);

    private void AddFolder(string path)
    {
        try
        {
            path = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Enter a full local path or UNC network path.");
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (folderList.Items.Cast<ListViewItem>().Any(item => string.Equals(item.Text, path, StringComparison.OrdinalIgnoreCase))) return;
            folderList.Items.Add(new ListViewItem([path, "Save to check availability"]) { Checked = true, ToolTipText = path });
            UpdateCollectionState();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { MessageBox.Show(this, ex.Message, "Invalid folder", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void Save()
    {
        try
        {
            status.Text = "Settings saved. Checking folders…";
            save(new Settings
            {
                Folders = folderList.Items.Cast<ListViewItem>().Select(item => item.Text).ToList(),
                DisabledFolders = folderList.Items.Cast<ListViewItem>().Where(item => !item.Checked).Select(item => item.Text).ToList(),
                IntervalSeconds = (int)interval.Value,
                WaitForIdleInput = waitForIdle.Checked,
                IdleSeconds = (int)idleSeconds.Value,
                IncludeSubfolders = recursive.Checked,
                SkipThumbnailFolders = skipThumbnails.Checked,
                MinimumWidthPercent = (int)minimumWidth.Value,
                MinimumHeightPercent = (int)minimumHeight.Value,
                MissingImageRetentionDays = (int)retentionDays.Value,
                TraySingleClick = ((TrayActionOption)traySingleClick.SelectedItem!).Action,
                TrayDoubleClick = ((TrayActionOption)trayDoubleClick.SelectedItem!).Action,
                MinimizeToTray = minimizeToTray.Checked,
                AccentColour = ((AccentOption)accentColour.SelectedItem!).Mode
            });
            minimizeToTrayEnabled = minimizeToTray.Checked;
        }
        catch (Exception ex)
        {
            status.Text = "Could not save settings.";
            MessageBox.Show(this, ex.Message, "Could not save settings", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    public void UpdateStatus(string text, FolderResult[] folders)
    {
        if (IsDisposed) return;
        status.Text = text;
        foreach (ListViewItem item in folderList.Items)
        {
            var result = folders.FirstOrDefault(f => string.Equals(f.Path, item.Text, StringComparison.OrdinalIgnoreCase));
            if (result != null) item.Tag = result;
            ShowFolderState(item);
        }
        UpdateCollectionState();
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
            item.ForeColor = folderList.ForeColor;
            item.ToolTipText = item.Text;
        }
    }
}
