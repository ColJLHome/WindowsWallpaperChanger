namespace WallpaperChanger;

internal static class SelfTests
{
    private sealed class ClickThroughTestOverlay : Form
    {
        protected override bool ShowWithoutActivation => true;

        public ClickThroughTestOverlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            Opacity = 0.01;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x00080000 | 0x00000020 | 0x08000000;
                return parameters;
            }
        }
    }

    public static void Run()
    {
        var passed = new List<string>();
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("FAILED: " + name);
            passed.Add(name);
        }

        var temporary = Path.Combine(Path.GetTempPath(), "WallpaperChanger-tests-" + Guid.NewGuid());
        Directory.CreateDirectory(temporary);
        try
        {
            using (var process = System.Diagnostics.Process.GetCurrentProcess())
            {
                var originalPriority = process.PriorityClass;
                try
                {
                    BackgroundPriority.Update(settingsVisible: false);
                    process.Refresh();
                    Check(process.PriorityClass == System.Diagnostics.ProcessPriorityClass.Idle, "Tray mode uses lowest process priority");
                    BackgroundPriority.Update(settingsVisible: true);
                    process.Refresh();
                    Check(process.PriorityClass == System.Diagnostics.ProcessPriorityClass.Normal, "Opening settings restores normal process priority");
                }
                finally { process.PriorityClass = originalPriority; }
            }
            var leftScreen = new Rectangle(-1920, 0, 1920, 1080);
            var rightScreen = new Rectangle(0, 0, 2560, 1440);
            Check(FullscreenWindows.Covers(leftScreen, leftScreen), "Detect exact fullscreen coverage on a negative-coordinate monitor");
            Check(!FullscreenWindows.Covers(leftScreen, rightScreen), "Fullscreen coverage does not pause a different monitor");
            Check(!FullscreenWindows.Covers(new Rectangle(0, 0, 2560, 1400), rightScreen), "A maximised window leaving room for the taskbar does not count as fullscreen");
            Check(FullscreenWindows.Covers(Rectangle.FromLTRB(-1920, 0, 2560, 1440), leftScreen)
                && FullscreenWindows.Covers(Rectangle.FromLTRB(-1920, 0, 2560, 1440), rightScreen), "A spanning fullscreen window protects every covered monitor");
            File.WriteAllText(Path.Combine(temporary, "photo.JPG"), "scanner fixture");
            File.WriteAllText(Path.Combine(temporary, "ignore.txt"), "not an image");
            Directory.CreateDirectory(Path.Combine(temporary, "nested"));
            File.WriteAllText(Path.Combine(temporary, "nested", "other.png"), "scanner fixture");
            Check(FolderScanner.Scan(temporary, false).Images.Length == 1, "Scan supported extensions without recursion");
            Check(FolderScanner.Scan(temporary, true).Images.Length == 2, "Scan subfolders");
            Check(!FolderScanner.Scan(Path.Combine(temporary, "missing"), true).Available, "Detect missing location");
            Check(FolderScanner.Scan(temporary, true).Available, "Detect recovered location");

            var monitors = new[] { "one", "two", "three" };
            var previous = new Dictionary<string, string> { ["one"] = "a.jpg", ["two"] = "b.jpg", ["three"] = "c.jpg" };
            for (var i = 0; i < 100; i++)
            {
                var chosen = WallpaperSelection.Choose(["a.jpg", "b.jpg", "c.jpg", "d.jpg", "A.JPG"], 3, previous, monitors);
                Check(chosen.Count == 3 && chosen.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 3, "Unique per-monitor selection " + i);
            }
            Check(WallpaperSelection.Choose([], 3, previous, monitors).Count == 0, "Handle empty collection");
            Check(WallpaperSelection.Choose(["a.jpg"], 3, previous, monitors).Count == 1, "Never duplicate insufficient images");
            using var desktop = new DesktopWallpaper();
            var connected = desktop.Monitors();
            Check(connected.Count > 0, $"Enumerate active monitors using Windows COM ({connected.Count})");
            Check(connected.All(monitor => monitor.Width > 0 && monitor.Height > 0), "Read active monitor pixel dimensions");
            Check(connected.All(monitor => monitor.Bounds.Size == new Size(monitor.Width, monitor.Height)), "Monitor bounds retain desktop positions and pixel dimensions");
            using (var fullscreen = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = connected[0].Bounds, ShowInTaskbar = false })
            {
                fullscreen.Show();
                Application.DoEvents();
                Check(FullscreenWindows.TryGetAppBounds(fullscreen.Handle, out var fullscreenBounds)
                    && FullscreenWindows.Covers(fullscreenBounds, connected[0].Bounds), "A regular borderless fullscreen app is still protected");
                Check(FullscreenWindows.CoveredMonitors(connected).Contains(connected[0].Id), "Detect a real borderless fullscreen window through Windows enumeration");
                fullscreen.Hide();
                Check(!FullscreenWindows.TryGetAppBounds(fullscreen.Handle, out _), "Hidden fullscreen windows do not pause rotation");
            }
            using (var overlay = new ClickThroughTestOverlay { Bounds = connected.Select(monitor => monitor.Bounds).Aggregate(Rectangle.Union) })
            {
                overlay.Show();
                Application.DoEvents();
                Check(!FullscreenWindows.TryGetAppBounds(overlay.Handle, out _), "A click-through overlay spanning both monitors does not pause either monitor");
                overlay.Hide();
            }
            using var normal = TrayIcons.Create(false);
            using var warning = TrayIcons.Create(true);
            Check(normal.Handle != IntPtr.Zero && warning.Handle != IntPtr.Zero, "Create both tray icons");
            using var form = new SettingsForm(new Settings { Folders = [temporary, @"\\server\photos"] }, _ => { }, () => { }, normal);
            form.UpdateStatus("2 monitors • 120 images • Every 300 seconds", [FolderScanner.Scan(temporary, true)]);
            form.Show();
            Application.DoEvents();
            using var preview = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(preview, new Rectangle(0, 0, form.Width, form.Height));
            preview.Save(Path.Combine(Path.GetTempPath(), "WallpaperChanger-settings.png"));
            form.Hide();
            Check(true, "Construct and render settings window");
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "WallpaperChanger-self-test.txt"), [$"PASS: {passed.Count(p => !p.StartsWith("SKIPPED"))} checks; {passed.Count(p => p.StartsWith("SKIPPED"))} skipped. No wallpapers were changed.", .. passed]);
        }
        finally { Directory.Delete(temporary, true); }
    }
}
