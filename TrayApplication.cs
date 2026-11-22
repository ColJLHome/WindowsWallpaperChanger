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
        if (settings.Folders.Count == 0 || loadError != null) ShowSettings();
        if (loadError != null) MessageBox.Show(loadError, "WallpaperChanger", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void ShowSettings()
    {
        if (window == null || window.IsDisposed)
            window = new SettingsForm(settings, ApplySettings, RequestChange, normalIcon);
        window.UpdateStatus(Status, folders);
        window.Show();
        if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
        window.Activate();
    }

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
        var images = folders.SelectMany(f => f.Images).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (monitors.Count == 0) { Status = "No active monitors found. Retrying automatically."; return; }
        if (images.Length < monitors.Count)
        {
            Status = $"Found {images.Length} image(s) for {monitors.Count} monitors. Add more images for unique wallpapers.";
            return;
        }
        var selected = WallpaperSelection.Choose(images, monitors.Count, current, monitors);
        var failures = new List<string>();
        for (var i = 0; i < monitors.Count; i++)
        {
            try { desktop.Set(monitors[i], selected[i]); current[monitors[i]] = selected[i]; }
            catch (Exception ex) { failures.Add($"Monitor {i + 1}: {ex.Message}"); }
        }
        Status = failures.Count > 0 ? string.Join("; ", failures) : $"{monitors.Count} monitors • {images.Length:N0} images • Changed at {DateTime.Now:t} • Every {settings.IntervalSeconds:N0} seconds";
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
