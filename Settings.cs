using System.Text.Json;
using System.Text.Json.Serialization;

namespace WallpaperChanger;

internal enum TrayClickAction
{
    DoNothing,
    ChangeWallpapers,
    OpenSettings
}

// How the Windows accent colour follows the wallpaper. Windows re-themes every
// window whenever it picks a new accent, so updating less often saves CPU.
internal enum AccentColourMode
{
    FollowWallpaper,
    UpdateHourly,
    KeepFixed
}

internal sealed class Settings
{
    public const TrayClickAction DefaultTraySingleClick = TrayClickAction.ChangeWallpapers;
    public const TrayClickAction DefaultTrayDoubleClick = TrayClickAction.OpenSettings;

    public List<string> Folders { get; set; } = [];
    // Folders kept in the list but not used for wallpapers (unticked in settings).
    public List<string> DisabledFolders { get; set; } = [];
    [JsonIgnore]
    public IReadOnlyList<string> EnabledFolders => Folders.Where(folder => !DisabledFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)).ToList();
    // A separate collection for the lock screen, which Windows also shows behind
    // the sign-in screen. Empty leaves the lock screen to Windows.
    public List<string> LockScreenFolders { get; set; } = [];
    public List<string> DisabledLockScreenFolders { get; set; } = [];
    [JsonIgnore]
    public IReadOnlyList<string> EnabledLockScreenFolders => LockScreenFolders.Where(folder => !DisabledLockScreenFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)).ToList();
    public int IntervalSeconds { get; set; } = 300;
    // Hold automatic changes until the keyboard and mouse have been left alone for a while.
    public bool WaitForIdleInput { get; set; } = true;
    public int IdleSeconds { get; set; } = InputIdle.DefaultSeconds;
    public bool IncludeSubfolders { get; set; } = true;
    public bool SkipThumbnailFolders { get; set; } = true;
    public const int MaximumSizePercent = 100;
    public int MinimumWidthPercent { get; set; }
    public int MinimumHeightPercent { get; set; }
    public const int MaximumArchiveDays = 3650;
    public int MissingImageRetentionDays { get; set; } = 7;
    public TrayClickAction TraySingleClick { get; set; } = DefaultTraySingleClick;
    public TrayClickAction TrayDoubleClick { get; set; } = DefaultTrayDoubleClick;
    public bool MinimizeToTray { get; set; }
    public AccentColourMode AccentColour { get; set; } = AccentColourMode.FollowWallpaper;

    // The lock-screen collection, scanned like the desktop one with the same filters.
    public Settings ForLockScreen()
    {
        var copy = (Settings)MemberwiseClone();
        copy.Folders = LockScreenFolders;
        copy.DisabledFolders = DisabledLockScreenFolders;
        return copy;
    }

    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WallpaperChanger");
    public static string FilePath => Path.Combine(DirectoryPath, "settings.json");

    public static Settings Load()
    {
        if (!File.Exists(FilePath)) return new();
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new();
        settings.Folders = (settings.Folders ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        settings.DisabledFolders = (settings.DisabledFolders ?? []).Where(p => settings.Folders.Contains(p, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        settings.LockScreenFolders = (settings.LockScreenFolders ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        settings.DisabledLockScreenFolders = (settings.DisabledLockScreenFolders ?? []).Where(p => settings.LockScreenFolders.Contains(p, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        settings.IntervalSeconds = Math.Clamp(settings.IntervalSeconds, 10, 604800);
        settings.IdleSeconds = Math.Clamp(settings.IdleSeconds, InputIdle.MinimumSeconds, InputIdle.MaximumSeconds);
        settings.MinimumWidthPercent = Math.Clamp(settings.MinimumWidthPercent, 0, MaximumSizePercent);
        settings.MinimumHeightPercent = Math.Clamp(settings.MinimumHeightPercent, 0, MaximumSizePercent);
        settings.MissingImageRetentionDays = Math.Clamp(settings.MissingImageRetentionDays, 1, MaximumArchiveDays);
        if (!Enum.IsDefined(settings.TraySingleClick)) settings.TraySingleClick = DefaultTraySingleClick;
        if (!Enum.IsDefined(settings.TrayDoubleClick)) settings.TrayDoubleClick = DefaultTrayDoubleClick;
        if (!Enum.IsDefined(settings.AccentColour)) settings.AccentColour = AccentColourMode.FollowWallpaper;
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(DirectoryPath);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, FilePath, true);
    }
}
