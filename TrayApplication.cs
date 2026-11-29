namespace WallpaperChanger;

internal sealed class TrayApplication : ApplicationContext
{
    private Settings settings;
    private readonly ImageCatalog catalog = ImageCatalog.ForCurrentUser();
    private readonly FolderScanner scanner;
    private readonly NotifyIcon tray;
    private readonly Icon normalIcon = TrayIcons.Create(false);
    private readonly Icon warningIcon = TrayIcons.Create(true);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private SettingsForm? window;
    private FolderResult[] folders = [];
    private readonly Dictionary<string, string> current = new();
    private readonly HashSet<string> deletedImages = new(StringComparer.OrdinalIgnoreCase);
    private bool choosingWallpaper;
    private DateTime nextChange = DateTime.UtcNow;
    private DateTime nextScan = DateTime.MinValue;
    private DateTime nextArchiveCleanup = DateTime.MinValue;
    private Task? archiveCleanup;
    private bool busy, exiting, forceChange;
    private int settingsVersion;
    private string monitorSignature = "";
    public string Status { get; private set; } = "Checking wallpaper folders…";

    public TrayApplication()
    {
        scanner = new(catalog: catalog);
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
        menu.Items.Add("Delete current wallpaper?", null, (_, _) => ShowCurrentWallpapers());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        tray = new NotifyIcon { Icon = normalIcon, Text = "WallpaperChanger", Visible = true, ContextMenuStrip = menu };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };
        tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };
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
        window.ShowInForeground();
    }

    private void UpdatePriority() => BackgroundPriority.Update(choosingWallpaper || window is { Visible: true, WindowState: not FormWindowState.Minimized });

    private void ShowCurrentWallpapers()
    {
        if (choosingWallpaper) return;
        choosingWallpaper = true;
        UpdatePriority();
        try
        {
            using var desktop = new DesktopWallpaper();
            var monitors = desktop.Monitors();
            var shown = monitors.Select((monitor, index) => new ShownWallpaper(monitor.Id,
                $"Monitor {index + 1} ({monitor.Width} ? {monitor.Height}, at {monitor.Bounds.X}, {monitor.Bounds.Y})", desktop.Get(monitor.Id)))
                .Where(image => !string.IsNullOrWhiteSpace(image.Path)).ToArray();
            using var dialog = new CurrentWallpapersForm(shown, normalIcon);
            dialog.ShowDialog();
            if (dialog.DeletedPaths.Count == 0) return;
            deletedImages.UnionWith(dialog.DeletedPaths);
            nextScan = DateTime.MinValue;
            // Query Windows again: another app may have changed a wallpaper while
            // the chooser was open. Keep every unaffected monitor unchanged.
            monitors = desktop.Monitors();
            var affected = monitors.Where(monitor => dialog.DeletedPaths.Contains(desktop.Get(monitor.Id)))
                .Select(monitor => monitor.Id).ToHashSet();
            if (affected.Count > 0) Rotate(desktop, monitors, affected);
            window?.UpdateStatus(Status, folders);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not manage current wallpapers:\n\n" + ex.Message, "WallpaperChanger", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { choosingWallpaper = false; UpdatePriority(); }
    }

    private void ApplySettings(Settings updated)
    {
        updated.Save();
        settings = updated;
        settingsVersion++;
        folders = [];
        nextScan = DateTime.MinValue;
        nextArchiveCleanup = DateTime.MinValue;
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
        if (busy || exiting || choosingWallpaper) return;
        busy = true;
        try
        {
            if (archiveCleanup is { IsCompleted: true } finishedCleanup)
            {
                archiveCleanup = null;
                await finishedCleanup;
            }
            if (archiveCleanup == null && DateTime.UtcNow >= nextArchiveCleanup)
            {
                var days = settings.MissingImageRetentionDays;
                archiveCleanup = Task.Run(() => catalog.DeleteExpired(DateTimeOffset.UtcNow, days));
                nextArchiveCleanup = DateTime.UtcNow.AddMinutes(1);
            }
            var version = settingsVersion;
            using var desktop = new DesktopWallpaper();
            var monitors = desktop.Monitors();
            var signature = string.Join(";", monitors.Select(monitor => $"{monitor.Id}:{monitor.Bounds}"));
            if (signature != monitorSignature)
            {
                monitorSignature = signature;
                folders = [];
                nextScan = DateTime.MinValue;
                forceChange = true;
            }
            if (DateTime.UtcNow >= nextScan)
            {
                var results = await scanner.ScanAsync(settings, monitors, waitForProgress: false);
                if (exiting || choosingWallpaper || version != settingsVersion) return;
                if (folders.Any(folder => folder.IsScanning) && results.All(folder => !folder.IsScanning)) forceChange = true;
                folders = results;
                nextScan = DateTime.UtcNow.AddSeconds(folders.Any(folder => folder.IsScanning) ? 5 : 30);
            }
            var needsAttention = folders.Any(f => f.HasWarnings || (!f.Available && !f.IsScanning));
            tray.Icon = needsAttention ? warningIcon : normalIcon;
            tray.Text = needsAttention ? "WallpaperChanger — folder needs attention" : "WallpaperChanger";
            if (settings.Folders.Count == 0) Status = "Add a folder to start your wallpaper collection.";
            else if (forceChange || DateTime.UtcNow >= nextChange)
            {
                forceChange = false;
                var rotationHandled = Rotate(desktop, monitors);
                // Retry promptly as new candidates arrive, rather than waiting
                // an entire rotation interval after an initially empty scan.
                var waitingForImages = !rotationHandled && folders.Any(folder => folder.IsScanning);
                nextChange = DateTime.UtcNow.AddSeconds(waitingForImages ? 1 : settings.IntervalSeconds);
                if (waitingForImages && nextScan > nextChange) nextScan = nextChange;
            }
            var availability = folders.Count(f => !f.Available && !f.IsScanning);
            var warnings = folders.Count(f => f.Available && f.HasWarnings);
            var scanning = folders.Count(f => f.IsScanning);
            window?.UpdateStatus(Status
                + (availability > 0 ? $"  •  {availability} folder(s) unavailable. Open Folder details for the error." : "")
                + (warnings > 0 ? $"  •  {warnings} folder(s) have skipped contents. Open Folder details." : "")
                + (scanning > 0 ? $"  •  {scanning} folder(s) still scanning in the background." : ""), folders);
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

    private bool Rotate(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors, IReadOnlySet<string>? onlyMonitors = null)
    {
        if (monitors.Count == 0) { Status = "No active monitors found. Retrying automatically."; return true; }
        var covered = FullscreenWindows.CoveredMonitors(monitors);
        var available = monitors.Where(monitor => !covered.Contains(monitor.Id)
            && (onlyMonitors == null || onlyMonitors.Contains(monitor.Id))).ToArray();
        if (available.Length == 0)
        {
            Status = "Wallpapers paused: fullscreen apps cover every monitor. Checking again at the next rotation.";
            return true;
        }
        // Reserve the actual wallpapers of paused screens, including those set
        // outside this process, so rotating other screens cannot duplicate them.
        var rotatingIds = available.Select(monitor => monitor.Id).ToHashSet();
        var reserved = monitors.Where(monitor => !rotatingIds.Contains(monitor.Id))
            .Select(monitor => desktop.Get(monitor.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var images = folders.SelectMany(f => f.Images).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(image => !reserved.Contains(image) && !deletedImages.Contains(image)).ToArray();
        var sizes = new Dictionary<string, Size>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
            foreach (var image in folder.ImageSizes) sizes[image.Key] = image.Value;
        var selected = WallpaperSelection.ChooseForMonitors(images, sizes, available, settings.MinimumWidthPercent, settings.MinimumHeightPercent, current);
        if (selected.Count != available.Length)
        {
            if (folders.Any(folder => folder.IsScanning))
            {
                Status = $"Scanning collection: {images.Length:N0} qualifying image(s) found so far. Waiting for images for every monitor.";
                return false;
            }
            Status = $"Found {images.Length} unreserved image(s) for {available.Length} rotating monitors. Add more images"
                + (settings.MinimumWidthPercent > 0 || settings.MinimumHeightPercent > 0 ? " or lower the minimum percentages" : "")
                + ". Each monitor needs a distinct qualifying image.";
            return false;
        }
        var failures = new List<string>();
        for (var i = 0; i < available.Length; i++)
        {
            try { desktop.Set(available[i].Id, selected[i]); current[available[i].Id] = selected[i]; }
            catch (Exception ex) { failures.Add($"Monitor {i + 1}: {ex.Message}"); }
        }
        Status = (failures.Count > 0 ? string.Join("; ", failures) : $"{available.Length} monitors • {images.Length:N0} images • Changed at {DateTime.Now:t} • Every {settings.IntervalSeconds:N0} seconds")
            + (covered.Count > 0 ? $" • {covered.Count} monitor(s) paused for fullscreen apps" : "");
        return true;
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
