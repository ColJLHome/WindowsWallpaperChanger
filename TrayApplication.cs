namespace WallpaperChanger;

internal sealed class TrayApplication : ApplicationContext
{
    private enum RotationResult { Handled, InsufficientImages, Deferred }

    private Settings settings;
    private readonly ImageCatalog catalog = ImageCatalog.ForCurrentUser();
    private readonly WallpaperStaging staging = new(Path.Combine(Settings.DirectoryPath, "wallpaper-staging"));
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
    private bool busy, exiting, forceChange, manualChange;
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
        menu.Items.Add("Delete current wallpaper…", null, async (_, _) => await ShowCurrentWallpapersAsync());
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

    private async Task ShowCurrentWallpapersAsync()
    {
        if (choosingWallpaper) return;
        choosingWallpaper = true;
        UpdatePriority();
        try
        {
            using var desktop = new DesktopWallpaper();
            var monitors = desktop.Monitors();
            var shown = monitors.Select((monitor, index) =>
            {
                var displayed = desktop.Get(monitor.Id);
                return new ShownWallpaper(monitor.Id,
                    $"Monitor {index + 1} ({monitor.Width} × {monitor.Height}, at {monitor.Bounds.X}, {monitor.Bounds.Y})",
                    staging.OriginalPath(displayed), displayed);
            })
                .Where(image => !string.IsNullOrWhiteSpace(image.Path)).ToArray();
            using var dialog = new CurrentWallpapersForm(shown, normalIcon);
            dialog.ShowDialog();
            if (dialog.DeletedPaths.Count == 0) return;
            deletedImages.UnionWith(dialog.DeletedPaths);
            scanner.RequestRefresh();
            nextScan = DateTime.MinValue;
            // Query Windows again: another app may have changed a wallpaper while
            // the chooser was open. Keep every unaffected monitor unchanged.
            monitors = desktop.Monitors();
            var affected = monitors.Where(monitor => dialog.DeletedPaths.Contains(staging.OriginalPath(desktop.Get(monitor.Id))))
                .Select(monitor => monitor.Id).ToHashSet();
            if (affected.Count > 0) await RotateAsync(desktop, monitors, affected);
            if (exiting) return;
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
        scanner.RequestRefresh();
        nextScan = DateTime.MinValue;
        nextArchiveCleanup = DateTime.MinValue;
        nextChange = DateTime.UtcNow.AddSeconds(settings.IntervalSeconds);
        forceChange = true;
        _ = TickAsync();
    }

    private void RequestChange()
    {
        manualChange = true;
        scanner.RequestRefresh();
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
                scanner.RequestRefresh();
                nextScan = DateTime.MinValue;
                forceChange = true;
            }
            if (DateTime.UtcNow >= nextScan)
            {
                var results = await scanner.ScanAsync(settings, monitors, waitForProgress: false);
                if (exiting || choosingWallpaper || version != settingsVersion) return;
                folders = results;
                nextScan = DateTime.UtcNow.AddSeconds(5);
            }
            var needsAttention = folders.Any(f => f.HasWarnings || (!f.Available && !f.IsScanning));
            tray.Icon = needsAttention ? warningIcon : normalIcon;
            tray.Text = needsAttention ? "WallpaperChanger — folder needs attention" : "WallpaperChanger";
            if (settings.Folders.Count == 0) Status = "Add a folder to start your wallpaper collection.";
            else if (manualChange || forceChange || DateTime.UtcNow >= nextChange)
            {
                var requestedManually = manualChange;
                manualChange = false;
                var result = await RotateAsync(desktop, monitors, waitForIdle: !requestedManually);
                if (exiting || choosingWallpaper || version != settingsVersion) return;
                if (result != RotationResult.Deferred)
                {
                    forceChange = false;
                    var waitingForImages = result == RotationResult.InsufficientImages && folders.Any(folder => folder.IsScanning);
                    if (waitingForImages && requestedManually) manualChange = true;
                    nextChange = DateTime.UtcNow.AddSeconds(waitingForImages ? 1 : settings.IntervalSeconds);
                    if (waitingForImages && nextScan > nextChange) nextScan = nextChange;
                }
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
            manualChange = false;
            window?.UpdateStatus(Status, folders);
        }
        finally { busy = false; }
    }

    private async Task<RotationResult> RotateAsync(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors,
        IReadOnlySet<string>? onlyMonitors = null, bool waitForIdle = false)
    {
        if (monitors.Count == 0) { Status = "No active monitors found. Retrying automatically."; return RotationResult.Handled; }
        if (waitForIdle && !InputIdle.CanRotate()) return DeferRotation();
        var covered = FullscreenWindows.CoveredMonitors(monitors);
        var available = monitors.Where(monitor => !covered.Contains(monitor.Id)
            && (onlyMonitors == null || onlyMonitors.Contains(monitor.Id))).ToArray();
        if (available.Length == 0)
        {
            Status = "Wallpapers paused: fullscreen apps cover every monitor. Checking again at the next rotation.";
            return RotationResult.Handled;
        }
        // Reserve the actual wallpapers of paused screens, including those set
        // outside this process, so rotating other screens cannot duplicate them.
        var rotatingIds = available.Select(monitor => monitor.Id).ToHashSet();
        var reserved = monitors.Where(monitor => !rotatingIds.Contains(monitor.Id))
            .Select(monitor => staging.OriginalPath(desktop.Get(monitor.Id))).ToHashSet(StringComparer.OrdinalIgnoreCase);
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
                return RotationResult.InsufficientImages;
            }
            Status = $"Found {images.Length} unreserved image(s) for {available.Length} rotating monitors. Add more images"
                + (settings.MinimumWidthPercent > 0 || settings.MinimumHeightPercent > 0 ? " or lower the minimum percentages" : "")
                + ". Each monitor needs a distinct qualifying image.";
            return RotationResult.InsufficientImages;
        }
        var version = settingsVersion;
        var failures = new List<string>();
        var prepared = await Task.WhenAll(selected.Select(async source =>
        {
            try { return (Path: await staging.PrepareAsync(source), Error: (string?)null); }
            catch (Exception ex) { return (Path: (string?)null, Error: ex.Message); }
        }));
        try
        {
            if (exiting || version != settingsVersion || (choosingWallpaper && onlyMonitors == null)
                || !monitors.SequenceEqual(desktop.Monitors())) return RotationResult.Deferred;
            if (waitForIdle && !InputIdle.CanRotate()) return DeferRotation();
            // A fullscreen window can open or move while a network copy runs.
            covered = FullscreenWindows.CoveredMonitors(monitors);
            var changed = 0;
            for (var i = 0; i < available.Length; i++)
            {
                var monitor = available[i];
                if (covered.Contains(monitor.Id)) continue;
                if (prepared[i].Path is not { } path)
                {
                    failures.Add($"Could not prepare {Path.GetFileName(selected[i])}: {prepared[i].Error}");
                    continue;
                }
                try
                {
                    desktop.Set(monitor.Id, path);
                    prepared[i] = (null, null); // Windows can continue to read this copy.
                    current[monitor.Id] = selected[i];
                    changed++;
                }
                catch (Exception ex) { failures.Add($"Monitor {i + 1}: {ex.Message}"); }
            }
            Status = (failures.Count > 0 ? string.Join("; ", failures) : changed == 0
                ? "Wallpaper rotation paused for fullscreen apps."
                : $"{changed} monitors • {images.Length:N0} images • Changed at {DateTime.Now:t} • Every {settings.IntervalSeconds:N0} seconds")
                + (covered.Count > 0 ? $" • {covered.Count} monitor(s) paused for fullscreen apps" : "");
            var inUse = monitors.Select(monitor => desktop.Get(monitor.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _ = Task.Run(() => staging.Prune(inUse));
            return RotationResult.Handled;
        }
        finally
        {
            for (var i = 0; i < prepared.Length; i++)
                if (prepared[i].Path is { } path && !string.Equals(path, selected[i], StringComparison.OrdinalIgnoreCase))
                    staging.Discard(path);
        }
    }

    private RotationResult DeferRotation()
    {
        Status = $"Wallpaper change waiting for {InputIdle.RequiredSeconds} seconds without keyboard or mouse input.";
        return RotationResult.Deferred;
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
