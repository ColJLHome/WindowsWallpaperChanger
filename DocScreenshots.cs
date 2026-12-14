using System.Drawing.Drawing2D;

namespace WallpaperChanger;

// Renders the settings window with made-up folders and generated images for the
// README. Run: WallpaperChanger.exe --screenshots <output folder>
// It never reads or changes your saved settings or wallpapers.
internal static class DocScreenshots
{
    public static void Run(string outputFolder)
    {
        Directory.CreateDirectory(outputFolder);
        var work = Path.Combine(Path.GetTempPath(), "WallpaperChanger-screenshots-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var dawn = Landscape(Path.Combine(work, "dawn.png"), Color.FromArgb(44, 62, 102), Color.FromArgb(232, 150, 92), Color.FromArgb(31, 47, 68), 0);
            var dusk = Landscape(Path.Combine(work, "dusk.png"), Color.FromArgb(24, 30, 64), Color.FromArgb(170, 96, 150), Color.FromArgb(20, 24, 40), 1);
            var forest = Landscape(Path.Combine(work, "forest.png"), Color.FromArgb(120, 170, 190), Color.FromArgb(214, 226, 200), Color.FromArgb(38, 70, 52), 2);

            string[] folders = [@"D:\Pictures\Wallpapers", @"\\nas\photos\Landscapes", @"E:\Photography\Travel"];
            var settings = new Settings { Folders = [.. folders], DisabledFolders = [folders[2]], LockScreenFolders = [@"D:\Pictures\Lock screen"], MinimumWidthPercent = 50, MinimumHeightPercent = 50 };
            using var icon = TrayIcons.Create(false);
            using var form = new SettingsForm(settings, _ => { }, () => { }, icon, new LoginStartup(@"Software\WallpaperChanger\Screenshots\NotRegistered", "screenshots"));
            form.ShowInForeground();
            form.UpdateStatus($"3 monitors • 2,318 images • Changed at {new DateTime(2026, 1, 1, 9, 41, 0):t} • Every 300 seconds",
            [
                new FolderResult(folders[0], true, [], "1,204 images"),
                new FolderResult(folders[1], true, [], "1,114 images"),
                new FolderResult(folders[2], true, [], "642 images")
            ]);
            form.UpdateLockScreenStatus($"Lock screen: Misty harbour.jpg • Changed at {new DateTime(2026, 1, 1, 8, 55, 0):t} • Changes each time you unlock",
                [new FolderResult(@"D:\Pictures\Lock screen", true, [], "86 images")]);
            form.ShowWallpapers(
            [
                new("Monitor 1", new Size(2560, 1440), @"D:\Pictures\Wallpapers\Dawn over the lake.jpg", dawn),
                new("Monitor 2", new Size(3840, 2160), @"\\nas\photos\Landscapes\Evening ridge.jpg", dusk),
                new("Monitor 3", new Size(1920, 1080), @"D:\Pictures\Wallpapers\Pine valley.jpg", forest)
            ]);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (form.LoadingWallpapers && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(10); }

            var tabs = Descendants(form).OfType<TabControl>().Single();
            foreach (TabPage page in tabs.TabPages)
            {
                tabs.SelectedTab = page;
                Application.DoEvents();
                using var bitmap = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.Combine(outputFolder, $"settings-{page.Text.ToLowerInvariant().Replace(' ', '-')}.png"));
            }
            form.Hide();
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string Landscape(string path, Color top, Color bottom, Color hills, int seed)
    {
        using var image = new Bitmap(1600, 900);
        using var graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var sky = new LinearGradientBrush(new Rectangle(0, 0, 1600, 900), top, bottom, 90f))
            graphics.FillRectangle(sky, 0, 0, 1600, 900);
        var random = new Random(seed);
        for (var layer = 0; layer < 3; layer++)
        {
            var baseline = 560 + layer * 110;
            var points = new List<PointF> { new(0, 900) };
            for (var x = 0; x <= 1600; x += 200) points.Add(new(x, baseline - random.Next(40, 160)));
            points.Add(new(1600, 900));
            var shade = 1 - (2 - layer) * 0.25;
            using var brush = new SolidBrush(Color.FromArgb(255 - (2 - layer) * 60, (int)(hills.R * shade), (int)(hills.G * shade), (int)(hills.B * shade)));
            graphics.FillClosedCurve(brush, [.. points], FillMode.Alternate, 0.3f);
        }
        image.Save(path);
        return path;
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
