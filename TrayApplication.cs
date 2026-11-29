namespace WallpaperChanger;

internal sealed class TrayApplication : ApplicationContext
{
    private Settings settings;
    private readonly FolderScanner scanner = new();
    private readonly NotifyIcon tray;
    private readonly Icon normalIcon = TrayIcons.Create(false);
    private readonly Icon warningIcon = TrayIcons.Create(true);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private SettingsForm? window;
    private FolderResult[] folders = [];
    private readonly Dictionary<string, string> current = new();
    private DateTime nextChange = DateTime.UtcNow;
    private DateTime nextScan = DateTime.MinValue;
    private bool busy, exiting, forceChange;
    private int settingsVersion;
    public string Status { get; private set; } = "Checking wallpaper folders…";

    public TrayApplication()
    {
        string? loadError = null;
        try { settings = Settings.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            settings = new();
            loadError = "Saved settings could not be loaded: " + ex.Message;
        }
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open settings", null, (_, _) => ShowSettings());
        menu.Items.Add("Change wallpapers now", null, (_, _) => RequestChange());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        tray = new NotifyIcon { Icon = normalIcon, Text = "WallpaperChanger", Visible = true, ContextMenuStrip = menu };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };
        timer.Tick += async (_, _) => await TickAsync();
        timer.Start();
        UpdatePriority();
        if (settings.Folders.Count == 0 || loadError != null) ShowSettings();
        if (loadError != null) MessageBox.Show(loadError, "WallpaperChanger", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void ShowSettings()
    {
        if (window == null || window.IsDisposed)
        {
            window = new SettingsForm(settings, ApplySettings, RequestChange, normalIcon);
            window.VisibleChanged += (_, _) => UpdatePriority();
            window.Resize += (_, _) => UpdatePriority();
        }
        BackgroundPriority.Update(settingsVisible: true);
        window.UpdateStatus(Status, folders);
        window.Show();
        if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
        window.Activate();
    }

    private void UpdatePriority() => BackgroundPriority.Update(window is { Visible: true, WindowState: not FormWindowState.Minimized });

    private void ApplySettings(Settings updated)
    {
        updated.Save();
        settings = updated;
        settingsVersion++;
        nextScan = DateTime.MinValue;
        nextChange = DateTime.UtcNow.AddSeconds(settings.IntervalSeconds);
        forceChange = true;
        _ = TickAsync();
    }

    private void RequestChange()
    {
        forceChange = true;
        nextScan = DateTime.MinValue;
        _ = TickAsync();
    }

    private async Task TickAsync()
    {
        if (busy || exiting) return;
        busy = true;
        try
        {
            var version = settingsVersion;
            if (DateTime.UtcNow >= nextScan)
            {
                var results = await scanner.ScanAsync(settings);
                if (exiting || version != settingsVersion) return;
                folders = results;
                nextScan = DateTime.UtcNow.AddSeconds(30);
            }
            tray.Icon = folders.Any(f => !f.Available) ? warningIcon : normalIcon;
            tray.Text = folders.Any(f => !f.Available) ? "WallpaperChanger — folder unavailable" : "WallpaperChanger";
            if (settings.Folders.Count == 0) Status = "Add a folder to start your wallpaper collection.";
            else if (forceChange || DateTime.UtcNow >= nextChange)
            {
                forceChange = false;
                Rotate();
                nextChange = DateTime.UtcNow.AddSeconds(settings.IntervalSeconds);
            }
            var availability = folders.Count(f => !f.Available);
            window?.UpdateStatus(Status + (availability > 0 ? $"  •  {availability} folder(s) unavailable; retrying every 30 seconds." : ""), folders);
        }
        catch (Exception ex)
        {
            Status = "Could not update wallpapers: " + ex.Message;
            nextChange = DateTime.UtcNow.AddSeconds(30);
            forceChange = false;
            window?.UpdateStatus(Status, folders);
        }
        finally { busy = false; }
    }

    private void Rotate()
    {
        using var desktop = new DesktopWallpaper();
        var monitors = desktop.Monitors();
        if (monitors.Count == 0) { Status = "No active monitors found. Retrying automatically."; return; }
        var covered = FullscreenWindows.CoveredMonitors(monitors);
        var available = monitors.Where(monitor => !covered.Contains(monitor.Id)).ToArray();
        if (available.Length == 0)
        {
            Status = "Wallpapers paused: fullscreen apps cover every monitor. Checking again at the next rotation.";
            return;
        }
        // Reserve the actual wallpapers of paused screens, including those set
        // outside this process, so rotating other screens cannot duplicate them.
        var reserved = monitors.Where(monitor => covered.Contains(monitor.Id))
            .Select(monitor => desktop.Get(monitor.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var images = folders.SelectMany(f => f.Images).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(image => !reserved.Contains(image)).ToArray();
        if (images.Length < available.Length)
        {
            Status = $"Found {images.Length} unreserved image(s) for {available.Length} rotating monitors. Add more images for unique wallpapers.";
            return;
        }
        var selected = WallpaperSelection.Choose(images, available.Length, current, available.Select(monitor => monitor.Id).ToArray());
        var failures = new List<string>();
        for (var i = 0; i < available.Length; i++)
        {
            try { desktop.Set(available[i].Id, selected[i]); current[available[i].Id] = selected[i]; }
            catch (Exception ex) { failures.Add($"Monitor {i + 1}: {ex.Message}"); }
        }
        Status = (failures.Count > 0 ? string.Join("; ", failures) : $"{available.Length} monitors • {images.Length:N0} images • Changed at {DateTime.Now:t} • Every {settings.IntervalSeconds:N0} seconds")
            + (covered.Count > 0 ? $" • {covered.Count} monitor(s) paused for fullscreen apps" : "");
    }

    protected override void ExitThreadCore()
    {
        exiting = true;
        timer.Stop();
        timer.Dispose();
        window?.Dispose();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        normalIcon.Dispose();
        warningIcon.Dispose();
        base.ExitThreadCore();
    }
}
