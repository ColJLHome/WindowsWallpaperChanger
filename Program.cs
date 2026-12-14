namespace WallpaperChanger;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
#pragma warning disable WFO5001 // Dark mode is still marked experimental; it themes title bars, scrollbars, headers and menus.
        Application.SetColorMode(SystemColorMode.Dark);
#pragma warning restore WFO5001
        if (args.Contains("--self-test"))
        {
            SelfTests.Run();
            return;
        }
        if (args.Length == 2 && args[0] == "--screenshots")
        {
            DocScreenshots.Run(Path.GetFullPath(args[1]));
            return;
        }
        if (args.Length == 2 && args[0] == "--set-lock-screen")
        {
            LockScreenImage.Set(Path.GetFullPath(args[1]));
            return;
        }
        if (args.Length == 3 && args[0] == "--diagnose-folder")
        {
            var settings = Settings.Load();
            settings.Folders = [Path.GetFullPath(args[1])];
            using var desktop = new DesktopWallpaper();
            var result = new FolderScanner().ScanAsync(settings, desktop.Monitors()).GetAwaiter().GetResult().Single();
            File.WriteAllText(args[2], "Read-only diagnostic snapshot. This diagnostic process exits after capturing the result; the tray app's scan runs independently.\r\n\r\n" + result.Diagnostics);
            return;
        }
        using var mutex = new Mutex(true, @"Local\WallpaperChanger.Desktop", out var first);
        if (!first)
        {
            if (!args.Contains("--startup"))
                MessageBox.Show("WallpaperChanger is already running. Click its picture-frame icon in the system tray.", "WallpaperChanger");
            return;
        }
        Application.Run(new TrayApplication());
    }
}
