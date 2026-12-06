using System.Diagnostics;
using Microsoft.Win32;

namespace WallpaperChanger;

// With Windows' automatic accent colour on, every wallpaper change makes Windows
// pick a new accent and re-theme every open window. That re-theme costs far
// more CPU than the wallpaper change itself. These opt-in modes turn the
// automatic accent off, either for good or between hourly updates, and restore
// the user's choice when switched back.
internal sealed class AccentColour(string restorePath, string desktopKeyPath = @"Control Panel\Desktop", string dwmKeyPath = @"Software\Microsoft\Windows\DWM")
{
    private const string AutomaticValue = "AutoColorization";
    private const string AccentValue = "AccentColor";
    private DateTime lastUpdate = DateTime.MinValue;
    private int? pendingOriginal;

    public TimeSpan UpdatePeriod { get; set; } = TimeSpan.FromHours(1);
    // Windows picks the new accent about half a second after the change.
    public TimeSpan UpdateTimeout { get; set; } = TimeSpan.FromSeconds(3);

    // True when Windows will pick a new accent after every wallpaper call in this
    // mode. Each call then re-themes every window, so a change should use one call.
    public bool WillFollowEveryCall(AccentColourMode mode)
    {
        if (mode != AccentColourMode.FollowWallpaper) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(desktopKeyPath);
            return key?.GetValue(AutomaticValue) is not 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return true; }
    }

    // Call just before a wallpaper change. Returns true when Windows should pick
    // a new accent from this wallpaper: call BeginUpdate just before the last
    // wallpaper call, then AfterChangeAsync once the wallpaper is set.
    public bool BeforeChange(AccentColourMode mode, DateTime now)
    {
        pendingOriginal = null;
        if (mode == AccentColourMode.FollowWallpaper)
        {
            Release();
            return false;
        }
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(desktopKeyPath);
            var automatic = key.GetValue(AutomaticValue) as int? ?? 0;
            int original;
            if (ReadRestore() is not { } restore)
            {
                if (automatic == 0) return false; // The user chose an accent colour in Windows.
                original = automatic;
                // Record the original before changing it, so a crash cannot lose it.
                WriteRestore(original, CurrentAccent());
                key.SetValue(AutomaticValue, 0, RegistryValueKind.DWord);
            }
            else
            {
                original = restore.Original;
                if (automatic != 0)
                {
                    // An update was interrupted, or automatic was turned back on in Windows.
                    WriteRestore(original, CurrentAccent());
                    key.SetValue(AutomaticValue, 0, RegistryValueKind.DWord);
                }
                else if (restore.Accent is { } recorded && recorded != CurrentAccent())
                {
                    // The user picked a colour in Windows. Keep it and stop managing the accent.
                    File.Delete(restorePath);
                    return false;
                }
            }
            if (mode != AccentColourMode.UpdateHourly || now - lastUpdate < UpdatePeriod) return false;
            pendingOriginal = original;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    // Turn automatic accent on for the next wallpaper call only.
    public void BeginUpdate()
    {
        if (pendingOriginal is not { } original) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(desktopKeyPath);
            key.SetValue(AutomaticValue, original, RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    // Wait until Windows has picked the new accent, then fix it again. Turning
    // automatic off straight away stops Windows from updating the accent at all.
    public async Task AfterChangeAsync(bool changed, DateTime now)
    {
        if (pendingOriginal is not { } original) return;
        pendingOriginal = null;
        try
        {
            if (changed)
            {
                var before = ReadRestore()?.Accent;
                var timer = Stopwatch.StartNew();
                while (timer.Elapsed < UpdateTimeout && CurrentAccent() == before) await Task.Delay(50);
                lastUpdate = now;
            }
            using var key = Registry.CurrentUser.CreateSubKey(desktopKeyPath);
            key.SetValue(AutomaticValue, 0, RegistryValueKind.DWord);
            WriteRestore(original, CurrentAccent());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    // Give the accent colour back to Windows' automatic choice, unless the user
    // has picked a colour in Windows since.
    public void Release()
    {
        try
        {
            if (ReadRestore() is not { } restore) return;
            using var key = Registry.CurrentUser.CreateSubKey(desktopKeyPath);
            if (key.GetValue(AutomaticValue) is 0 && (restore.Accent == null || restore.Accent == CurrentAccent()))
                key.SetValue(AutomaticValue, restore.Original, RegistryValueKind.DWord);
            File.Delete(restorePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    private int? CurrentAccent()
    {
        using var key = Registry.CurrentUser.OpenSubKey(dwmKeyPath);
        return key?.GetValue(AccentValue) as int?;
    }

    // First line: the user's AutoColorization value. Second line: the accent
    // colour this app last left in place, used to notice a manual choice.
    private (int Original, int? Accent)? ReadRestore()
    {
        if (!File.Exists(restorePath)) return null;
        var lines = File.ReadAllLines(restorePath);
        if (lines.Length == 0 || !int.TryParse(lines[0], out var original)) return null;
        return (original, lines.Length > 1 && int.TryParse(lines[1], out var accent) ? accent : null);
    }

    private void WriteRestore(int original, int? accent)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(restorePath)!);
        File.WriteAllText(restorePath, accent is { } value ? $"{original}\n{value}" : original.ToString());
    }
}
