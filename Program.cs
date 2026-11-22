namespace WallpaperChanger;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Contains("--self-test"))
        {
            SelfTests.Run();
            return;
        }
        using var mutex = new Mutex(true, @"Local\WallpaperChanger.Desktop", out var first);
        if (!first)
        {
            MessageBox.Show("WallpaperChanger is already running. Click its picture-frame icon in the system tray.", "WallpaperChanger");
            return;
        }
        Application.Run(new TrayApplication());
    }
}
