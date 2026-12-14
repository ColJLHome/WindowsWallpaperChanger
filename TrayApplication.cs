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
    private static readonly TimeSpan PrepareTimeout = TimeSpan.FromSeconds(30);
    private double recentPreparationSeconds = 3;
    private TimeSpan PrepareLead => LeadTime(settings.IntervalSeconds, recentPreparationSeconds);
    // Leave a gap after Explorer's work on short rotations. Slow shares can use
    // nearly the full interval without also shortening their read timeout.
    internal static TimeSpan LeadTime(int interval, double seconds) =>
        TimeSpan.FromSeconds(Math.Clamp(Math.Ceiling(seconds * 1.5 + 2), 3, Math.Min(interval - 1, 30)));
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
    private bool busy, exiting, forceChange, manualChange, displaysChanged, refreshAfterManual;
    private DateTime retryAfter;
    private CancellationTokenSource? activePreparation;
    private int settingsVersion;
    private string monitorSignature = "";
    public string Status { get; private set; } = "Checking wallpaper folders…";
    // The lock screen has its own folders and scanner. A new picture is chosen
    // at startup, each time the computer is unlocked, and on request.
    private readonly FolderScanner lockScanner;
    private FolderResult[] lockFolders = [];
    private DateTime nextLockScan = DateTime.MinValue;
    private bool lockScreenDue = true, lockScreenWorking, wasLocked;
    private string? lockScreenSource;
    private string lockScreenStatus = "";

    public TrayApplication()
    {
        scanner = new(catalog: catalog);
        lockScanner = new(catalog: catalog);
        wasLocked = ScreenVisibility.SessionState().Locked;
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
        screen.Changed += OnVisibilityChanged;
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
            window = new SettingsForm(settings, ApplySettings, RequestChange, normalIcon, changeLockScreen: RequestLockScreenChange)
            {
                Schedule = () => (nextChange, TimeSpan.FromSeconds(settings.IntervalSeconds)),
                FolderEnabledChanged = (path, enabled) => SetFolderEnabled(path, enabled, lockScreen: false),
                LockScreenFolderEnabledChanged = (path, enabled) => SetFolderEnabled(path, enabled, lockScreen: true)
            };
            window.VisibleChanged += (_, _) => UpdatePriority();
            window.MonitorsRearranged += arrangement.Save;
            window.WallpaperDeleteRequested += async item => await DeleteFromSettingsAsync(item);
            var minimized = false;
            window.Resize += (_, _) =>
            {
                UpdatePriority();
                var restoring = minimized && window.WindowState != FormWindowState.Minimized;
                minimized = window.WindowState == FormWindowState.Minimized;
                if (restoring) RefreshSettingsPreview();
            };
        }
        BackgroundPriority.Update(settingsVisible: true);
        window.UpdateStatus(Status, folders);
        window.UpdateLockScreenStatus(lockScreenStatus, lockFolders);
        window.ShowInForeground();
        RefreshSettingsPreview();
    }

    private void RefreshSettingsPreview()
    {
        try
        {
            using var desktop = new DesktopWallpaper();
            RefreshNowShowing(desktop, ActiveMonitors(desktop));
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
    }

    private void RefreshNowShowing(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors)
    {
        if (window is not { IsDisposed: false, Visible: true, WindowState: not FormWindowState.Minimized }) return;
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
        InvalidatePreparation();
        scanner.RequestRefresh();
        nextScan = DateTime.MinValue;
        // Query Windows again: another app may have changed a wallpaper while
        // the prompt was open. Keep every unaffected monitor unchanged.
        var monitors = desktop.Monitors();
        var affected = monitors.Where(monitor => deleted.Contains(staging.OriginalPath(desktop.Get(monitor.Id), monitor.Id)))
            .Select(monitor => monitor.Id).ToHashSet();
        if (affected.Count > 0) await RotateAsync(desktop, monitors, affected);
        if (exiting) return;
        timer.Interval = 1000;
        timer.Start();
        RefreshNowShowing(desktop, monitors);
        window?.UpdateStatus(Status, folders);
    }

    private void ApplySettings(Settings updated)
    {
        updated.Save();
        if (updated.AccentColour == AccentColourMode.FollowWallpaper) accentColour.Release();
        trayClickTimer.Stop();
        if (settings.MissingImageRetentionDays != updated.MissingImageRetentionDays)
            nextArchiveCleanup = DateTime.MinValue;
        if (!settings.EnabledLockScreenFolders.SequenceEqual(updated.EnabledLockScreenFolders, StringComparer.OrdinalIgnoreCase))
            lockScreenDue = true;
        lockFolders = [];
        nextLockScan = DateTime.MinValue;
        settings = updated;
        settingsVersion++;
        InvalidatePreparation();
        folders = [];
        // ScanAsync already invalidates changed filters and starts new locations.
        // Saving tray, timing or accent preferences need not re-list a share.
        nextScan = DateTime.MinValue;
        nextChange = DateTime.UtcNow.AddSeconds(settings.IntervalSeconds);
        forceChange = true;
        _ = TickAsync();
    }

    // Applies one folder tickbox at once, leaving any other unsaved edits in the window alone.
    // Folders added in the window but not yet saved wait for Save settings.
    private void SetFolderEnabled(string path, bool enabled, bool lockScreen)
    {
        if (!(lockScreen ? settings.LockScreenFolders : settings.Folders).Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        if ((lockScreen ? settings.DisabledLockScreenFolders : settings.DisabledFolders).Contains(path, StringComparer.OrdinalIgnoreCase) != enabled) return;
        var updated = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(settings))!;
        var disabled = lockScreen ? updated.DisabledLockScreenFolders : updated.DisabledFolders;
        disabled.RemoveAll(folder => string.Equals(folder, path, StringComparison.OrdinalIgnoreCase));
        if (!enabled) disabled.Add(path);
        try { updated.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(window, ex.Message, "Could not save folder change", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        settings = updated;
        if (lockScreen)
        {
            settingsVersion++; // Drops lock screen work started from the old folder set.
            lockFolders = lockFolders.Where(folder => updated.EnabledLockScreenFolders.Contains(folder.Path, StringComparer.OrdinalIgnoreCase)).ToArray();
            lockScreenDue = true;
            nextLockScan = DateTime.MinValue;
            _ = UpdateLockScreenAsync();
            return;
        }
        var inUse = updated.EnabledFolders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        folders = folders.Where(folder => inUse.Contains(folder.Path)).ToArray();
        settingsVersion++; // Drops any rotation prepared from the old folder set.
        InvalidatePreparation();
        nextScan = DateTime.MinValue;
        _ = TickAsync();
    }

    private void RequestChange()
    {
        manualChange = true;
        refreshAfterManual = true;
        retryAfter = DateTime.MinValue;
        _ = TickAsync();
    }

    private void RequestLockScreenChange()
    {
        lockScreenDue = true;
        nextLockScan = DateTime.MinValue;
        _ = UpdateLockScreenAsync();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        displaysChanged = true;
        InvalidatePreparation();
        _ = TickAsync();
    }

    private void OnVisibilityChanged()
    {
        if (exiting) return;
        // Pick the next lock screen picture once the current one has been seen.
        var locked = ScreenVisibility.SessionState().Locked;
        if (wasLocked && !locked && settings.EnabledLockScreenFolders.Count > 0)
        {
            lockScreenDue = true;
            nextLockScan = DateTime.MinValue;
        }
        wasLocked = locked;
        retryAfter = DateTime.MinValue;
        // Wake on the UI message loop, outside the power/session notification.
        timer.Interval = 100;
        timer.Start();
    }

    private void InvalidatePreparation()
    {
        retryAfter = DateTime.MinValue;
        preparedFor = DateTime.MinValue;
        DiscardPreparedRotation();
        activePreparation?.Cancel();
    }

    // The next time a tick has work: polling a folder scan, preparing or making
    // a change, or catalog maintenance. Monitor changes raise an event instead.
    private DateTime NextWork()
    {
        if (displaysChanged || manualChange) return DateTime.MinValue;
        var next = nextScan < nextArchiveCleanup ? nextScan : nextArchiveCleanup;
        if (settings.EnabledLockScreenFolders.Count > 0 && nextLockScan < next) next = nextLockScan;
        if (settings.EnabledFolders.Count == 0) return next;
        var rotation = forceChange ? DateTime.MinValue : nextChange;
        if (!forceChange && knownMonitors.Count > 0 && preparedRotation == null && preparedFor != nextChange)
            rotation -= PrepareLead;
        if (rotation < retryAfter) rotation = retryAfter;
        return next < rotation ? next : rotation;
    }

    private async Task TickAsync()
    {
        if (busy || exiting) return;
        if (choosingWallpaper) { timer.Interval = 1000; timer.Start(); return; }
        timer.Stop();
        var checkDisplays = displaysChanged;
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
            if (DateTime.UtcNow >= nextLockScan) _ = UpdateLockScreenAsync();
            var version = settingsVersion;
            // While input is holding a due rotation, only a fullscreen app can
            // make other monitors eligible. Avoid COM and topology work on each retry.
            if (!checkDisplays && !manualChange && DateTime.UtcNow < nextScan
                && (forceChange || DateTime.UtcNow >= nextChange) && settings.WaitForIdleInput && !InputIdle.CanRotate(settings.IdleSeconds)
                && knownMonitors.Count > 0 && screen.HiddenReason() == null
                && FullscreenWindows.CoveredMonitors(knownMonitors).Count == 0)
            {
                DeferRotation();
                return;
            }
            using var desktop = new DesktopWallpaper();
            var monitors = ActiveMonitors(desktop);
            var signature = string.Join(";", monitors.Select(monitor => $"{monitor.Id}:{monitor.Bounds}"));
            if (signature != monitorSignature)
            {
                monitorSignature = signature;
                InvalidatePreparation();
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
                nextScan = scanner.NextPollUtc(results);
            }
            var needsAttention = folders.Any(f => f.HasWarnings || (!f.Available && !f.IsScanning));
            var icon = needsAttention ? warningIcon : normalIcon;
            if (tray.Icon != icon)
            {
                tray.Icon = icon;
                tray.Text = needsAttention ? "WallpaperChanger — folder needs attention" : "WallpaperChanger";
            }
            if (settings.EnabledFolders.Count == 0)
            {
                manualChange = forceChange = refreshAfterManual = false;
                Status = settings.Folders.Count == 0 ? "Add a folder to start your wallpaper collection."
                    : "Tick at least one folder under File locations to use its images.";
            }
            else if (!manualChange && (forceChange || DateTime.UtcNow >= nextChange) && screen.HiddenReason() is { } hidden)
            {
                retryAfter = DateTime.UtcNow.AddSeconds(30);
                Status = $"Wallpaper changes paused while {hidden}. The next change waits until the desktop is visible.";
            }
            else if (manualChange || forceChange || DateTime.UtcNow >= nextChange)
            {
                var requestedManually = manualChange;
                manualChange = false;
                var refresh = refreshAfterManual;
                refreshAfterManual = false;
                var result = await RotateAsync(desktop, monitors, scheduled: !requestedManually);
                if (exiting || choosingWallpaper || version != settingsVersion) return;
                // A manual request uses the current pool before it starts a new scan.
                // Retry once against fresh candidates, without invalidating that scan on every poll.
                if (refresh)
                {
                    scanner.RequestRefresh();
                    nextScan = DateTime.MinValue;
                }
                if (result == RotationResult.Handled) RefreshNowShowing(desktop, monitors);
                if (result != RotationResult.Deferred)
                {
                    forceChange = false;
                    retryAfter = DateTime.MinValue;
                    var waitingForImages = result == RotationResult.InsufficientImages && (refresh || folders.Any(folder => folder.IsScanning));
                    if (waitingForImages && requestedManually) manualChange = true;
                    nextChange = DateTime.UtcNow.AddSeconds(waitingForImages ? 1 : settings.IntervalSeconds);
                    if (waitingForImages && nextScan > nextChange) nextScan = nextChange;
                }
            }
            else if (preparedRotation == null && preparedFor != nextChange && monitors.Count > 0
                && DateTime.UtcNow >= nextChange - PrepareLead)
            {
                preparedFor = nextChange; // One attempt per scheduled change.
                if (screen.HiddenReason() == null) PrepareAhead(desktop, monitors);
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
        finally
        {
            busy = false;
            if (!exiting) ScheduleTick();
        }
    }

    private void ScheduleTick()
    {
        timer.Interval = (int)Math.Clamp(Math.Ceiling((NextWork() - DateTime.UtcNow).TotalMilliseconds), 1000, 3600000);
        timer.Start();
    }

    // Scans the lock screen folders and, when due, sets a new lock screen picture.
    // Runs beside desktop rotation, so a slow share for one cannot hold up the other.
    private async Task UpdateLockScreenAsync()
    {
        if (lockScreenWorking || exiting) return;
        var lockSettings = settings.ForLockScreen();
        if (lockSettings.EnabledFolders.Count == 0)
        {
            lockFolders = [];
            nextLockScan = DateTime.MaxValue;
            lockScreenStatus = settings.LockScreenFolders.Count == 0
                ? "Windows chooses the lock screen picture. Add a folder to use your own."
                : "Tick at least one folder to use its pictures on the lock screen.";
            window?.UpdateLockScreenStatus(lockScreenStatus, lockFolders);
            return;
        }
        lockScreenWorking = true;
        var version = settingsVersion;
        try
        {
            if (knownMonitors.Count == 0)
            {
                using var desktop = new DesktopWallpaper();
                ActiveMonitors(desktop);
            }
            // The lock screen fills the primary monitor, so image size limits use that one.
            var primary = knownMonitors.Where(monitor => monitor.Bounds.Location == Point.Empty).Take(1).ToList();
            if (primary.Count == 0) primary = knownMonitors.Take(1).ToList();
            var results = await lockScanner.ScanAsync(lockSettings, primary, waitForProgress: false);
            if (exiting || version != settingsVersion) return;
            lockFolders = results;
            nextLockScan = lockScanner.NextPollUtc(results);
            var scanning = results.Any(folder => folder.IsScanning);
            if (!lockScreenDue)
            {
                if (lockScreenStatus.Length == 0) lockScreenStatus = "Lock screen ready. A new picture is chosen each time you unlock the computer.";
                return;
            }
            var candidates = results.SelectMany(folder => folder.Images).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(path => !deletedImages.Contains(path) && !lockScanner.FailedDecodes.Contains(path)).ToList();
            if (candidates.Count > 1) candidates.RemoveAll(path => string.Equals(path, lockScreenSource, StringComparison.OrdinalIgnoreCase));
            if (candidates.Count == 0)
            {
                lockScreenStatus = scanning ? "Scanning lock screen folders…" : "No qualifying pictures found in the lock screen folders.";
                if (!scanning) lockScreenDue = false;
                return;
            }
            var source = candidates[Random.Shared.Next(candidates.Count)];
            string? file = null;
            try
            {
                file = await staging.PrepareForWindowsAsync(source, Color.Black);
                await Task.Run(() => LockScreenImage.Set(file));
                lockScreenDue = false;
                lockScreenSource = source;
                lockScreenStatus = $"Lock screen: {Path.GetFileName(source)} • Changed at {DateTime.Now:t} • Changes each time you unlock";
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or WallpaperDecodeException)
            {
                // The picture left its folder or cannot be read. Choose again after a fresh scan.
                if (ex is WallpaperDecodeException) lockScanner.ReportDecodeFailure(source);
                else deletedImages.Add(source);
                lockScanner.RequestRefresh();
                nextLockScan = DateTime.UtcNow.AddSeconds(5);
                lockScreenStatus = $"Skipped {Path.GetFileName(source)}: {ex.Message}";
            }
            finally
            {
                if (file != null && !string.Equals(file, source, StringComparison.OrdinalIgnoreCase)) staging.Discard(file);
            }
        }
        catch (Exception ex)
        {
            lockScreenDue = false;
            nextLockScan = DateTime.UtcNow.AddMinutes(1);
            lockScreenStatus = "Could not set the lock screen picture: " + ex.Message;
        }
        finally
        {
            lockScreenWorking = false;
            if (!exiting)
            {
                var scanningCount = lockFolders.Count(folder => folder.IsScanning);
                window?.UpdateLockScreenStatus(lockScreenStatus + (scanningCount > 0 ? $"  •  {scanningCount} folder(s) still scanning." : ""), lockFolders);
                if (!busy) ScheduleTick();
            }
        }
    }

    private async Task<RotationResult> RotateAsync(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors,
        IReadOnlySet<string>? onlyMonitors = null, bool scheduled = false)
    {
        var waitForIdle = scheduled && settings.WaitForIdleInput;
        if (monitors.Count == 0) { Status = "No active monitors found. Retrying automatically."; return RotationResult.Handled; }
        var covered = FullscreenWindows.CoveredMonitors(monitors);
        var available = monitors.Where(monitor => !covered.Contains(monitor.Id)
            && (onlyMonitors == null || onlyMonitors.Contains(monitor.Id))).ToArray();
        if (available.Length == 0)
        {
            DiscardPreparedRotation();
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
        reserved.UnionWith(scanner.FailedDecodes);
        RefreshPool();
        var imageCount = wallpaperPool.CountAvailable(reserved);
        var position = desktop.Position;
        var fit = monitors.Count > 1 ? fitPreference.Resolve(position) : WallpaperFit.Fill;
        var background = desktop.BackgroundColor;
        var direct = SetsEachMonitor(position, monitors, available.Length);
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
        using var owner = ready?.Owner ?? new CancellationTokenSource();
        activePreparation = owner;
        try
        {
            if (!direct)
                return await ApplySpannedAsync(desktop, monitors, available, selected, imageCount, onlyMonitors, scheduled,
                    settingsVersion, fit, background, ready?.Composite, owner.Token);
            return await ApplyDirectAsync(desktop, monitors, available, selected, imageCount, onlyMonitors, scheduled,
                settingsVersion, background, ready?.Files, owner.Token);
        }
        finally { if (activePreparation == owner) activePreparation = null; }
    }

    private async Task<RotationResult> ApplyDirectAsync(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors,
        WallpaperMonitor[] available, List<string> selected, int imageCount, IReadOnlySet<string>? onlyMonitors,
        bool scheduled, int version, Color background, Task<string>[]? files, CancellationToken cancellation)
    {
        var failures = new List<string>();
        var prepared = await Task.WhenAll(selected.Select(async (source, i) =>
        {
            try
            {
                var file = files?[i] ?? staging.PrepareForWindowsAsync(source, background, owner: cancellation);
                return (Path: await file, Error: (string?)null);
            }
            catch (Exception ex)
            {
                if (ex is WallpaperDecodeException) scanner.ReportDecodeFailure(source);
                if (ex is FileNotFoundException or DirectoryNotFoundException or WallpaperDecodeException)
                {
                    scanner.RequestRefresh();
                    nextScan = DateTime.MinValue;
                }
                return (Path: (string?)null, Error: ex.Message);
            }
        }));
        try
        {
            if (cancellation.IsCancellationRequested || !StillCurrent(desktop, monitors, onlyMonitors, version, scheduled)) return RotationResult.Deferred;
            // A fullscreen window can open or move while a network copy runs.
            var covered = FullscreenWindows.CoveredMonitors(monitors);
            if (scheduled && settings.WaitForIdleInput && covered.Count == 0 && !InputIdle.CanRotate(settings.IdleSeconds)) return DeferRotation();
            // Monitors covered by fullscreen apps keep their wallpaper untouched.
            var order = Enumerable.Range(0, available.Length).Where(i => !covered.Contains(available[i].Id) && prepared[i].Path != null)
                .OrderBy(i => available[i].Bounds.Location == Point.Empty ? 1 : 0).ToArray(); // Primary last: it sets the accent.
            for (var i = 0; i < available.Length; i++)
                if (!covered.Contains(available[i].Id) && prepared[i].Path == null)
                    failures.Add($"Could not prepare {Path.GetFileName(selected[i])}: {prepared[i].Error}");
            // Fit is global. Leaving Span with even one missing target would put
            // the old desktop-wide composite on the unchanged monitor.
            var position = desktop.Position;
            if (!CanApplyDirect(position, order.Length, monitors.Count))
            {
                Status = failures.Count > 0 ? string.Join("; ", failures) : "Wallpapers paused for fullscreen apps.";
                if (failures.Count == 0 && order.Length > 0) return RotationResult.Deferred;
                return nextScan == DateTime.MinValue ? RotationResult.InsufficientImages : RotationResult.Handled;
            }
            if (position != WallpaperFit.Fit) desktop.Position = WallpaperFit.Fit;
            var updateAccent = accentColour.BeforeChange(settings.AccentColour, DateTime.UtcNow);
            var changed = 0;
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

    internal static bool CanApplyDirect(WallpaperFit position, int targets, int monitors) =>
        targets > 0 && (position != WallpaperFit.Span || targets == monitors);

    // Multiple monitors share one spanned image, so Windows re-themes once per
    // rotation. Monitors that are not rotating keep their current picture.
    private async Task<RotationResult> ApplySpannedAsync(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors,
        WallpaperMonitor[] rotating, List<string> selected, int imageCount, IReadOnlySet<string>? onlyMonitors, bool scheduled, int version,
        WallpaperFit fit, Color background, Task<string>? preparedComposite, CancellationToken cancellation)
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
            path = await (preparedComposite ?? staging.ComposeAsync(parts, fit, background, owner: cancellation));
        }
        catch (OperationCanceledException) { return RotationResult.Deferred; }
        catch (Exception ex)
        {
            Status = "Could not prepare wallpapers: " + ex.Message;
            if (ex is not (FileNotFoundException or DirectoryNotFoundException or WallpaperDecodeException)) return RotationResult.Handled;
            if (ex is WallpaperDecodeException invalid) scanner.ReportDecodeFailure(invalid.SourcePath);
            // An image left its folder since the last scan. Skip it and choose again.
            if (ex is FileNotFoundException { FileName: { } missing }) deletedImages.Add(missing);
            scanner.RequestRefresh();
            nextScan = DateTime.MinValue;
            return RotationResult.InsufficientImages;
        }
        try
        {
            if (cancellation.IsCancellationRequested || !StillCurrent(desktop, monitors, onlyMonitors, version, scheduled)) return RotationResult.Deferred;
            // A fullscreen window can open or move while images load. Keep the
            // composite only if every newly covered monitor already keeps its picture.
            var covered = FullscreenWindows.CoveredMonitors(monitors);
            if (!covered.IsSubsetOf(keptIds)) return RotationResult.Deferred;
            if (scheduled && settings.WaitForIdleInput && covered.Count == 0 && !InputIdle.CanRotate(settings.IdleSeconds)) return DeferRotation();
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
        IReadOnlyList<WallpaperMonitor> Monitors, WallpaperFit Fit, Color Background, int SettingsVersion, CancellationTokenSource Owner);

    // With automatic accent on, Windows re-themes every window after each call,
    // so several monitors share one spanned image set in a single call. Otherwise
    // each monitor gets its own image: Windows decoding two JPEGs costs less than
    // the app rendering and Windows decoding one desktop-sized composite.
    private bool SetsEachMonitor(WallpaperFit position, IReadOnlyList<WallpaperMonitor> monitors, int rotating) =>
        monitors.Count == 1 || (!accentColour.WillFollowEveryCall(settings.AccentColour)
            && (rotating == monitors.Count || position != WallpaperFit.Span));

    private void RefreshPool()
    {
        if (indexedFolders.Length == folders.Length && indexedFolders.Zip(folders).All(pair =>
            pair.First.Images == pair.Second.Images && pair.First.ImageSizes == pair.Second.ImageSizes)) return;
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
        var position = desktop.Position;
        var fit = monitors.Count > 1 ? fitPreference.Resolve(position) : WallpaperFit.Fill;
        var background = desktop.BackgroundColor;
        var reserved = new HashSet<string>(deletedImages, StringComparer.OrdinalIgnoreCase);
        reserved.UnionWith(scanner.FailedDecodes);
        var selection = wallpaperPool.Choose(monitors, settings.MinimumWidthPercent, settings.MinimumHeightPercent, current, reserved);
        if (selection.Count != monitors.Count) return;
        var owner = new CancellationTokenSource();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        preparedRotation = SetsEachMonitor(position, monitors, monitors.Count)
            ? new(selection, null, selection.Select(source => staging.PrepareForWindowsAsync(source, background, PrepareTimeout, owner.Token)).ToArray(),
                monitors.ToList(), fit, background, settingsVersion, owner)
            : new(selection, staging.ComposeAsync(monitors.Select((monitor, i) => new CompositePart(monitor, selection[i])).ToList(), fit, background, PrepareTimeout, owner.Token),
                null, monitors.ToList(), fit, background, settingsVersion, owner);
        _ = TrackPreparationAsync(preparedRotation, started);
    }

    private async Task TrackPreparationAsync(PreparedRotation rotation, long started)
    {
        try
        {
            if (rotation.Composite != null) await rotation.Composite;
            else await Task.WhenAll(rotation.Files!);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) { } // The commit handles errors. Slow failures also need more lead.
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds;
        recentPreparationSeconds = Math.Max(elapsed, recentPreparationSeconds * 0.75);
    }

    // Recheck the layout, settings and collection. A newly covered monitor
    // invalidates a whole composite, but the other direct files can still be used.
    private PreparedRotation? TakePreparedRotation(IReadOnlyList<WallpaperMonitor> monitors, WallpaperMonitor[] rotating,
        IReadOnlySet<string> reserved, WallpaperFit fit, Color background, bool direct)
    {
        var prepared = preparedRotation;
        preparedRotation = null;
        if (prepared == null) return null;
        if (prepared.SettingsVersion == settingsVersion && prepared.Fit == fit && prepared.Background == background
            && (direct ? prepared.Files != null : prepared.Composite != null)
            && prepared.Monitors.SequenceEqual(monitors))
        {
            bool Allowed(string path) => wallpaperPool.Contains(path) && !reserved.Contains(path);
            if (rotating.Length == monitors.Count && prepared.Selection.All(Allowed)) return prepared;
            if (rotating.Length < monitors.Count && prepared.Files is { } files)
            {
                var keep = Enumerable.Range(0, monitors.Count).Where(i => rotating.Contains(monitors[i])).ToArray();
                if (keep.All(i => Allowed(prepared.Selection[i])))
                {
                    for (var i = 0; i < files.Length; i++)
                        if (!keep.Contains(i)) DiscardFile(files[i], prepared.Selection[i]);
                    return prepared with
                    {
                        Selection = keep.Select(i => prepared.Selection[i]).ToList(),
                        Files = keep.Select(i => files[i]).ToArray()
                    };
                }
            }
        }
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
        prepared.Owner.Cancel();
        prepared.Owner.Dispose();
        if (prepared.Files != null)
            for (var i = 0; i < prepared.Files.Length; i++)
                DiscardFile(prepared.Files[i], prepared.Selection[i]);
        if (prepared.Composite != null) DiscardFile(prepared.Composite, null);
    }

    private void DiscardFile(Task<string> file, string? source) =>
        _ = file.ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && !string.Equals(source, task.Result, StringComparison.OrdinalIgnoreCase))
                staging.Discard(task.Result);
        }, TaskScheduler.Default);

    private bool StillCurrent(DesktopWallpaper desktop, IReadOnlyList<WallpaperMonitor> monitors, IReadOnlySet<string>? onlyMonitors, int version, bool scheduled) =>
        !exiting && version == settingsVersion && !(choosingWallpaper && onlyMonitors == null)
        && (!scheduled || screen.HiddenReason() == null)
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
        var waiting = $"Wallpaper change waiting for {settings.IdleSeconds:N0} seconds without keyboard or mouse input.";
        retryAfter = DateTime.UtcNow.AddSeconds(1);
        if (Status != waiting)
        {
            Status = waiting;
            window?.UpdateStatus(Status, folders);
        }
        return RotationResult.Deferred;
    }

    protected override void ExitThreadCore()
    {
        exiting = true;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        InvalidatePreparation();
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
