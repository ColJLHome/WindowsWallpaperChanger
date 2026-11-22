namespace WallpaperChanger;

internal static class SelfTests
{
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
            try
            {
                var connected = desktop.Monitors();
                Check(connected.Count > 0, $"Enumerate active monitors using Windows COM ({connected.Count})");
            }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                passed.Add($"SKIPPED live monitor enumeration: Windows returned 0x{ex.HResult:X8}: {ex.Message}");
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
