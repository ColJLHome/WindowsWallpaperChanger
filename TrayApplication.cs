namespace WallpaperChanger;

internal sealed class TrayApplication : ApplicationContext
{
    private enum RotationResult { Handled, InsufficientImages, Deferred }

    private Settings settings;
    private readonly ImageCatalog catalog = ImageCatalog.ForCurrentUser();
    private readonly WallpaperStaging staging = new(Path.Combine(Settings.DirectoryPath, "wallpaper-staging"));
    private readonly FitPreference fitPreference = new(Path.Combine(Settings.DirectoryPath, "wallpaper-fit"));
    private readonly AccentColour accentColour = new(Path.Combine(Settings.DirectoryPath, "accent-restore"));
    private readonly MonitorArrangement arrangement = new(Path.Combine(Settings.DirectoryPath, "monitor-order"));
    private readonly ScreenVisibility screen = new();
    // Choose and render the next spanned wallpaper this long before it is due,
    // leaving time to copy images from slow network folders.
    private static readonly TimeSpan PrepareLead = TimeSpan.FromSeconds(30);
    private readonly FolderScanner scanner;
    private readonly NotifyIcon tray;
    private readonly Icon normalIcon = TrayIcons.Create(false);
    private readonly Icon warningIcon = TrayIcons.Create(true);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer trayClickTimer = new();
    private SettingsForm? window;
    private FolderResult[] folders = [];
    private FolderResult[] indexedFolders = [];
    private WallpaperPool wallpaperPool = new([]);
    private PreparedRotation? preparedRotation;
    private DateTime preparedFor;
    private List<WallpaperMonitor> knownMonitors = [];
    private readonly Dictionary<string, string> current = new();
    private readonly HashSet<string> deletedImages = new(StringComparer.OrdinalIgnoreCase);
    private bool choosingWallpaper;
    private DateTime nextChange = DateTime.UtcNow;
    private DateTime nextScan = DateTime.MinValue;
    private DateTime nextArchiveCleanup = DateTime.MinValue;
    private DateTime nextStagingPrune = DateTime.MinValue;
    private Task? archiveCleanup;
    private bool busy, exiting, forceChange, manualChange, displaysChanged;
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
        tray.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || settings.TraySingleClick == TrayClickAction.DoNothing) return;
            trayClickTimer.Interval = SystemInformation.DoubleClickTime;
            trayClickTimer.Start();
        };
        // NotifyIcon raises the first click before reporting a double-click.
        tray.MouseDoubleClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            trayClickTimer.Stop();
            RunTrayAction(settings.TrayDoubleClick);
        };
        trayClickTimer.Tick += (_, _) =>
        {
            trayClickTimer.Stop();
            RunTrayAction(settings.TraySingleClick);
        };
        timer.Tick += async (_, _) => await TickAsync();
        timer.Start();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        UpdatePriority();
        if (settings.Folders.Count == 0 || loadError != null) ShowSettings();
        if (loadError != null) MessageBox.Show(loadError, "WallpaperChanger", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void RunTrayAction(TrayClickAction action)
    {
        switch (action)
        {
            case TrayClickAction.ChangeWallpapers:
                RequestChange();
                break;
            case TrayClickAction.OpenSettings:
                ShowSettings();
                break;
        }
    }

    private void ShowSettings()
    {
        if (window == null || window.IsDisposed)
        {
            window = new SettingsForm(settings, ApplySettings, RequestChange, normalIcon)
            {
                Schedule = () => (nextChange, TimeSpan.FromSeconds(settings.IntervalSeconds)),
                FolderEnabledChanged = SetFolderEnabled
            };
            window.VisibleChanged += (_, _) => UpdatePriority();
            window.MonitorsRearranged += arrangement.Save;
            window.WallpaperDeleteRequested += async item => await DeleteFromSettingsAsync(item);
            window.Resize += (_, _) => UpdatePriority();
        }
        BackgroundPriority.Update(settingsVisible: true);
        window.UpdateStatus(Status, folders);
        window.ShowInForeground();
        try
        {
            using var desktop = new DesktopWallpaper();
            RefreshNowShowing(desktop, ActiveMonitors(desktop));
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
    }

    private void RefreshNowShowing(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors)
    {
        if (window is not { IsDisposed: false, Visible: true }) return;
        // Numbered in Windows' order, shown in the order the user arranged them.
        var numbered = monitors.Select((monitor, index) => (monitor, number: index + 1)).ToDictionary(pair => pair.monitor, pair => pair.number);
        window.ShowWallpapers(arrangement.Arrange(monitors).Select(monitor =>
        {
            var displayed = desktop.Get(monitor.Id);
            return new NowShowingItem($"Monitor {numbered[monitor]}", new Size(monitor.Width, monitor.Height),
                staging.OriginalPath(displayed, monitor.Id), staging.IsComposite(displayed) ? null : displayed, monitor.Id);
        }).Where(item => !string.IsNullOrWhiteSpace(item.Path)).ToArray());
    }

    private void UpdatePriority() => BackgroundPriority.Update(choosingWallpaper || window is { Visible: true, WindowState: not FormWindowState.Minimized });

    private List<WallpaperMonitor> ActiveMonitors(DesktopWallpaper desktop)
    {
        if (knownMonitors.Count == 0 || !DisplayTopology.Matches(knownMonitors))
            knownMonitors = desktop.Monitors();
        return knownMonitors;
    }

    private async Task ShowCurrentWallpapersAsync()
    {
        if (choosingWallpaper) return;
        choosingWallpaper = true;
        UpdatePriority();
        try
        {
            using var desktop = new DesktopWallpaper();
            var monitors = ActiveMonitors(desktop);
            var shown = monitors.Select((monitor, index) =>
            {
                var displayed = desktop.Get(monitor.Id);
                return new ShownWallpaper(monitor.Id,
                    $"Monitor {index + 1} ({monitor.Width} × {monitor.Height}, at {monitor.Bounds.X}, {monitor.Bounds.Y})",
                    staging.OriginalPath(displayed, monitor.Id), staging.IsComposite(displayed) ? null : displayed);
            })
                .Where(image => !string.IsNullOrWhiteSpace(image.Path)).ToArray();
            using var dialog = new CurrentWallpapersForm(shown, normalIcon);
            dialog.ShowDialog();
            await AfterDeletedAsync(desktop, dialog.DeletedPaths);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not manage current wallpapers:\n\n" + ex.Message, "WallpaperChanger", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { choosingWallpaper = false; UpdatePriority(); }
    }

    private async Task DeleteFromSettingsAsync(NowShowingItem item)
    {
        if (choosingWallpaper || window == null) return;
        choosingWallpaper = true;
        UpdatePriority();
        try
        {
            if (!CurrentWallpapersForm.ConfirmAndDelete(window, $"{item.Monitor} ({item.Resolution.Width} × {item.Resolution.Height})", item.Path)) return;
            using var desktop = new DesktopWallpaper();
            await AfterDeletedAsync(desktop, new HashSet<string>([item.Path], StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            MessageBox.Show(window, "Could not manage current wallpapers:\n\n" + ex.Message, "WallpaperChanger", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { choosingWallpaper = false; UpdatePriority(); }
    }

    // Stops deleted files being chosen again and replaces them on any monitor still showing them.
    private async Task AfterDeletedAsync(DesktopWallpaper desktop, IReadOnlySet<string> deleted)
    {
        if (deleted.Count == 0) return;
        deletedImages.UnionWith(deleted);
        scanner.RequestRefresh();
        nextScan = DateTime.MinValue;
        // Query Windows again: another app may have changed a wallpaper while
        // the prompt was open. Keep every unaffected monitor unchanged.
        var monitors = desktop.Monitors();
        var affected = monitors.Where(monitor => deleted.Contains(staging.OriginalPath(desktop.Get(monitor.Id), monitor.Id)))
            .Select(monitor => monitor.Id).ToHashSet();
        if (affected.Count > 0) await RotateAsync(desktop, monitors, affected);
        if (exiting) return;
        RefreshNowShowing(desktop, monitors);
        window?.UpdateStatus(Status, folders);
    }

    private void ApplySettings(Settings updated)
    {
        updated.Save();
        if (updated.AccentColour == AccentColourMode.FollowWallpaper) accentColour.Release();
        trayClickTimer.Stop();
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

    // Applies one folder tickbox at once, leaving any other unsaved edits in the window alone.
    // Folders added in the window but not yet saved wait for Save settings.
    private void SetFolderEnabled(string path, bool enabled)
    {
        if (!settings.Folders.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        if (settings.DisabledFolders.Contains(path, StringComparer.OrdinalIgnoreCase) != enabled) return;
        var updated = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(settings))!;
        updated.DisabledFolders.RemoveAll(folder => string.Equals(folder, path, StringComparison.OrdinalIgnoreCase));
        if (!enabled) updated.DisabledFolders.Add(path);
        try { updated.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(window, ex.Message, "Could not save folder change", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        settings = updated;
        var inUse = updated.EnabledFolders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        folders = folders.Where(folder => inUse.Contains(folder.Path)).ToArray();
        settingsVersion++; // Drops any rotation prepared from the old folder set.
        nextScan = DateTime.MinValue;
        _ = TickAsync();
    }

    private void RequestChange()
    {
        manualChange = true;
        scanner.RequestRefresh();
        nextScan = DateTime.MinValue;
        _ = TickAsync();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        displaysChanged = true;
        _ = TickAsync();
    }

    // The next time a tick has work: polling a folder scan, preparing or making
    // a change, or catalog maintenance. Monitor changes raise an event instead.
    private DateTime NextWork()
    {
        var next = nextScan < nextChange ? nextScan : nextChange;
        if (knownMonitors.Count > 0 && preparedRotation == null && preparedFor != nextChange && nextChange - PrepareLead < next)
            next = nextChange - PrepareLead;
        return nextArchiveCleanup < next ? nextArchiveCleanup : next;
    }

    private async Task TickAsync()
    {
        if (busy || exiting || choosingWallpaper) return;
        // Most seconds have nothing due. Skip the wallpaper and display queries
        // unless the settings window shows live status.
        if (!manualChange && !forceChange && !displaysChanged && window is not { Visible: true } && DateTime.UtcNow < NextWork()) return;
        displaysChanged = false;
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
                nextArchiveCleanup = DateTime.UtcNow.AddHours(1);
            }
            var version = settingsVersion;
            using var desktop = new DesktopWallpaper();
            var monitors = ActiveMonitors(desktop);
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
            else if (settings.EnabledFolders.Count == 0) Status = "Tick at least one folder under File locations to use its images.";
            else if (!manualChange && (forceChange || DateTime.UtcNow >= nextChange) && screen.HiddenReason() is { } hidden)
                Status = $"Wallpaper changes paused while {hidden}. The next change waits until the desktop is visible.";
            else if (manualChange || forceChange || DateTime.UtcNow >= nextChange)
            {
                var requestedManually = manualChange;
                manualChange = false;
                var result = await RotateAsync(desktop, monitors, waitForIdle: !requestedManually && settings.WaitForIdleInput);
                if (exiting || choosingWallpaper || version != settingsVersion) return;
                if (result == RotationResult.Handled) RefreshNowShowing(desktop, monitors);
                if (result != RotationResult.Deferred)
                {
                    forceChange = false;
                    var waitingForImages = result == RotationResult.InsufficientImages && folders.Any(folder => folder.IsScanning);
                    if (waitingForImages && requestedManually) manualChange = true;
                    nextChange = DateTime.UtcNow.AddSeconds(waitingForImages ? 1 : settings.IntervalSeconds);
                    if (waitingForImages && nextScan > nextChange) nextScan = nextChange;
                }
            }
            else if (preparedRotation == null && preparedFor != nextChange && monitors.Count > 0
                && DateTime.UtcNow >= nextChange - PrepareLead && screen.HiddenReason() == null)
            {
                preparedFor = nextChange; // One attempt per scheduled change.
                PrepareAhead(desktop, monitors);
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
        var covered = FullscreenWindows.CoveredMonitors(monitors);
        var available = monitors.Where(monitor => !covered.Contains(monitor.Id)
            && (onlyMonitors == null || onlyMonitors.Contains(monitor.Id))).ToArray();
        if (available.Length == 0)
        {
            Status = "Wallpapers paused: fullscreen apps cover every monitor. Checking again at the next rotation.";
            return RotationResult.Handled;
        }
        // Fullscreen protection is per monitor. Input in a game should not
        // defer scheduled rotations on the other displays.
        if (waitForIdle && covered.Count == 0 && !InputIdle.CanRotate(settings.IdleSeconds)) return DeferRotation();
        // Reserve the actual wallpapers of paused screens, including those set
        // outside this process, so rotating other screens cannot duplicate them.
        var rotatingIds = available.Select(monitor => monitor.Id).ToHashSet();
        var reserved = monitors.Where(monitor => !rotatingIds.Contains(monitor.Id))
            .Select(monitor => staging.OriginalPath(desktop.Get(monitor.Id), monitor.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        reserved.UnionWith(deletedImages);
        RefreshPool();
        var imageCount = wallpaperPool.CountAvailable(reserved);
        var fit = monitors.Count > 1 ? fitPreference.Resolve(desktop.Position) : WallpaperFit.Fill;
        var background = desktop.BackgroundColor;
        var direct = SetsEachMonitor(desktop, monitors, available.Length);
        var ready = TakePreparedRotation(monitors, available, reserved, fit, background, direct);
        var selected = ready?.Selection
            ?? wallpaperPool.Choose(available, settings.MinimumWidthPercent, settings.MinimumHeightPercent, current, reserved);
        if (selected.Count != available.Length)
        {
            if (folders.Any(folder => folder.IsScanning))
            {
                Status = $"Scanning collection: {imageCount:N0} qualifying image(s) found so far. Waiting for images for every monitor.";
                return RotationResult.InsufficientImages;
            }
            Status = $"Found {imageCount:N0} unreserved image(s) for {available.Length} rotating monitors. Add more images"
                + (settings.MinimumWidthPercent > 0 || settings.MinimumHeightPercent > 0 ? " or lower the minimum percentages" : "")
                + ". Each monitor needs a distinct qualifying image.";
            return RotationResult.InsufficientImages;
        }
        var version = settingsVersion;
        if (!direct)
            return await ApplySpannedAsync(desktop, monitors, available, selected, imageCount, onlyMonitors, waitForIdle, version, fit, background, ready?.Composite);
        var failures = new List<string>();
        var prepared = await Task.WhenAll(selected.Select(async (source, i) =>
        {
            try
            {
                if (ready?.Files?[i] is { } file)
                    try { return (Path: await file, Error: (string?)null); }
                    catch (Exception) { } // Try once more below, as for an unprepared change.
                return (Path: await staging.PrepareForWindowsAsync(source, background), Error: (string?)null);
            }
            catch (Exception ex) { return (Path: (string?)null, Error: ex.Message); }
        }));
        try
        {
            if (!StillCurrent(desktop, monitors, onlyMonitors, version)) return RotationResult.Deferred;
            // A fullscreen window can open or move while a network copy runs.
            covered = FullscreenWindows.CoveredMonitors(monitors);
            if (waitForIdle && covered.Count == 0 && !InputIdle.CanRotate(settings.IdleSeconds)) return DeferRotation();
            // Leaving Span would stretch the old composite across a monitor that
            // a fullscreen app has kept. Wait for the next change instead.
            if (desktop.Position == WallpaperFit.Span && covered.Count > 0 && monitors.Count > 1) return RotationResult.Deferred;
            // Show the whole of each image, letterboxed with the background colour.
            // Span would show only part of it, and Fill crops tall or wide images.
            if (desktop.Position != WallpaperFit.Fit) desktop.Position = WallpaperFit.Fit;
            var updateAccent = accentColour.BeforeChange(settings.AccentColour, DateTime.UtcNow);
            var changed = 0;
            // Monitors covered by fullscreen apps keep their wallpaper untouched.
            var order = Enumerable.Range(0, available.Length).Where(i => !covered.Contains(available[i].Id) && prepared[i].Path != null)
                .OrderBy(i => available[i].Bounds.Location == Point.Empty ? 1 : 0).ToArray(); // Primary last: it sets the accent.
            for (var i = 0; i < available.Length; i++)
                if (!covered.Contains(available[i].Id) && prepared[i].Path == null)
                    failures.Add($"Could not prepare {Path.GetFileName(selected[i])}: {prepared[i].Error}");
            foreach (var i in order)
            {
                var monitor = available[i];
                var path = prepared[i].Path!;
                try
                {
                    if (updateAccent && i == order[^1]) accentColour.BeginUpdate();
                    desktop.Set(monitor.Id, path);
                    prepared[i] = (null, null); // Windows can continue to read this copy.
                    current[monitor.Id] = selected[i];
                    changed++;
                }
                catch (Exception ex) { failures.Add($"Monitor {i + 1}: {ex.Message}"); }
            }
            if (updateAccent) await accentColour.AfterChangeAsync(changed > 0, DateTime.UtcNow);
            Finish(desktop, monitors, failures, changed, imageCount, covered.Count);
            return RotationResult.Handled;
        }
        finally
        {
            for (var i = 0; i < prepared.Length; i++)
                if (prepared[i].Path is { } path && !string.Equals(path, selected[i], StringComparison.OrdinalIgnoreCase))
                    staging.Discard(path);
        }
    }

    // Multiple monitors share one spanned image, so Windows re-themes once per
    // rotation. Monitors that are not rotating keep their current picture.
    private async Task<RotationResult> ApplySpannedAsync(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors,
        WallpaperMonitor[] rotating, List<string> selected, int imageCount, IReadOnlySet<string>? onlyMonitors, bool waitForIdle, int version,
        WallpaperFit fit, Color background, Task<string>? preparedComposite)
    {
        var parts = new List<CompositePart>(monitors.Count);
        var keptIds = new HashSet<string>();
        foreach (var monitor in monitors)
        {
            var index = Array.IndexOf(rotating, monitor);
            if (index >= 0) { parts.Add(new(monitor, selected[index])); continue; }
            keptIds.Add(monitor.Id);
            var displayed = desktop.Get(monitor.Id);
            var original = staging.OriginalPath(displayed, monitor.Id);
            // Prefer pixels already on this computer: the current composite or a staged copy.
            parts.Add(staging.CropFor(displayed, monitor) is { } crop ? new(monitor, original, Crop: crop, Kept: true)
                : new(monitor, original, ReadFrom: staging.IsComposite(displayed) ? null : displayed, Kept: true));
        }
        string path;
        try
        {
            path = preparedComposite == null ? await staging.ComposeAsync(parts, fit, background)
                : await preparedComposite.ContinueWith(task => task.IsCompletedSuccessfully ? Task.FromResult(task.Result)
                    : staging.ComposeAsync(parts, fit, background), TaskScheduler.Default).Unwrap();
        }
        catch (Exception ex)
        {
            Status = "Could not prepare wallpapers: " + ex.Message;
            if (ex is not (FileNotFoundException or DirectoryNotFoundException)) return RotationResult.Handled;
            // An image left its folder since the last scan. Skip it and choose again.
            if (ex is FileNotFoundException { FileName: { } missing }) deletedImages.Add(missing);
            scanner.RequestRefresh();
            nextScan = DateTime.MinValue;
            return ex is FileNotFoundException { FileName: not null } ? RotationResult.Deferred : RotationResult.Handled;
        }
        try
        {
            if (!StillCurrent(desktop, monitors, onlyMonitors, version)) return RotationResult.Deferred;
            // A fullscreen window can open or move while images load. Keep the
            // composite only if every newly covered monitor already keeps its picture.
            var covered = FullscreenWindows.CoveredMonitors(monitors);
            if (!covered.IsSubsetOf(keptIds)) return RotationResult.Deferred;
            if (waitForIdle && covered.Count == 0 && !InputIdle.CanRotate(settings.IdleSeconds)) return DeferRotation();
            var updateAccent = accentColour.BeforeChange(settings.AccentColour, DateTime.UtcNow);
            try
            {
                if (updateAccent) accentColour.BeginUpdate();
                desktop.SetSpanned(path);
                path = ""; // Windows now reads this file.
            }
            finally { if (updateAccent) await accentColour.AfterChangeAsync(path.Length == 0, DateTime.UtcNow); }
            for (var i = 0; i < rotating.Length; i++) current[rotating[i].Id] = selected[i];
            Finish(desktop, monitors, [], rotating.Length, imageCount, covered.Count);
            return RotationResult.Handled;
        }
        catch (Exception ex)
        {
            Status = "Could not set wallpapers: " + ex.Message;
            return RotationResult.Handled;
        }
        finally { if (path.Length > 0) staging.Discard(path); }
    }

    // Composite is one spanned image; Files holds one local image per monitor.
    private sealed record PreparedRotation(List<string> Selection, Task<string>? Composite, Task<string>[]? Files,
        IReadOnlyList<WallpaperMonitor> Monitors, WallpaperFit Fit, Color Background, int SettingsVersion);

    // With automatic accent on, Windows re-themes every window after each call,
    // so several monitors share one spanned image set in a single call. Otherwise
    // each monitor gets its own image: Windows decoding two JPEGs costs less than
    // the app rendering and Windows decoding one desktop-sized composite.
    private bool SetsEachMonitor(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors, int rotating) =>
        monitors.Count == 1 || (!accentColour.WillFollowEveryCall(settings.AccentColour)
            && (rotating == monitors.Count || desktop.Position != WallpaperFit.Span));

    private void RefreshPool()
    {
        if (indexedFolders.SequenceEqual(folders, ReferenceEqualityComparer.Instance)) return;
        wallpaperPool = new(folders);
        indexedFolders = folders;
    }

    // Choose and render the next rotation in the background before it is due,
    // so the swap only hands Windows a finished local file. The process runs at
    // idle priority in the tray, so this work yields to everything else.
    private void PrepareAhead(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors)
    {
        DiscardPreparedRotation();
        // A covered monitor keeps its wallpaper, so an all-monitor image would be
        // thrown away. The change prepares only what it needs when it is due.
        if (FullscreenWindows.CoveredMonitors(monitors).Count > 0) return;
        RefreshPool();
        var fit = monitors.Count > 1 ? fitPreference.Resolve(desktop.Position) : WallpaperFit.Fill;
        var background = desktop.BackgroundColor;
        var selection = wallpaperPool.Choose(monitors, settings.MinimumWidthPercent, settings.MinimumHeightPercent, current, deletedImages);
        if (selection.Count != monitors.Count) return;
        preparedRotation = SetsEachMonitor(desktop, monitors, monitors.Count)
            ? new(selection, null, selection.Select(source => staging.PrepareForWindowsAsync(source, background, PrepareLead)).ToArray(),
                monitors.ToList(), fit, background, settingsVersion)
            : new(selection, staging.ComposeAsync(monitors.Select((monitor, i) => new CompositePart(monitor, selection[i])).ToList(), fit, background, PrepareLead),
                null, monitors.ToList(), fit, background, settingsVersion);
    }

    // Use the prepared rotation only if it still matches what a fresh choice
    // would be allowed to show: every monitor rotates, nothing changed layout,
    // look or settings, and every image is still in the collection and unreserved.
    private PreparedRotation? TakePreparedRotation(IReadOnlyList<WallpaperMonitor> monitors, WallpaperMonitor[] rotating,
        IReadOnlySet<string> reserved, WallpaperFit fit, Color background, bool direct)
    {
        var prepared = preparedRotation;
        preparedRotation = null;
        if (prepared == null) return null;
        if (prepared.SettingsVersion == settingsVersion && prepared.Fit == fit && prepared.Background == background
            && (direct ? prepared.Files != null : prepared.Composite != null)
            && rotating.Length == monitors.Count && prepared.Monitors.SequenceEqual(monitors)
            && prepared.Selection.All(path => wallpaperPool.Contains(path) && !reserved.Contains(path)))
            return prepared;
        Discard(prepared);
        return null;
    }

    private void DiscardPreparedRotation()
    {
        if (preparedRotation is { } prepared) Discard(prepared);
        preparedRotation = null;
    }

    private void Discard(PreparedRotation prepared)
    {
        foreach (var task in prepared.Files ?? [])
            _ = task.ContinueWith(file => { if (file.IsCompletedSuccessfully) staging.Discard(file.Result); }, TaskScheduler.Default);
        _ = prepared.Composite?.ContinueWith(task => { if (task.IsCompletedSuccessfully) staging.Discard(task.Result); }, TaskScheduler.Default);
    }

    private bool StillCurrent(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors, IReadOnlySet<string>? onlyMonitors, int version) =>
        !exiting && version == settingsVersion && !(choosingWallpaper && onlyMonitors == null)
        && (DisplayTopology.Matches(monitors) || monitors.SequenceEqual(desktop.Monitors()));

    private void Finish(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors, List<string> failures, int changed, int imageCount, int coveredCount)
    {
        Status = (failures.Count > 0 ? string.Join("; ", failures) : changed == 0
            ? "Wallpaper rotation paused for fullscreen apps."
            : $"{changed} monitors • {imageCount:N0} images • Changed at {DateTime.Now:t} • Every {settings.IntervalSeconds:N0} seconds")
            + (coveredCount > 0 ? $" • {coveredCount} monitor(s) paused for fullscreen apps" : "");
        if (DateTime.UtcNow >= nextStagingPrune)
        {
            var inUse = monitors.Select(monitor => desktop.Get(monitor.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _ = Task.Run(() => staging.Prune(inUse));
            nextStagingPrune = DateTime.UtcNow.AddMinutes(10);
        }
    }

    private RotationResult DeferRotation()
    {
        Status = $"Wallpaper change waiting for {settings.IdleSeconds:N0} seconds without keyboard or mouse input.";
        return RotationResult.Deferred;
    }

    protected override void ExitThreadCore()
    {
        exiting = true;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        DiscardPreparedRotation();
        screen.Dispose();
        timer.Stop();
        timer.Dispose();
        trayClickTimer.Dispose();
        window?.Dispose();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        normalIcon.Dispose();
        warningIcon.Dispose();
        base.ExitThreadCore();
    }
}
