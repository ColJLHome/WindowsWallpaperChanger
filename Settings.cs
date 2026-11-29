using System.Text.Json;

namespace WallpaperChanger;

internal sealed class Settings
{
    public List<string> Folders { get; set; } = [];
    public int IntervalSeconds { get; set; } = 300;
    public bool IncludeSubfolders { get; set; } = true;
    public const int MaximumSizePercent = 1000;
    public int MinimumWidthPercent { get; set; }
    public int MinimumHeightPercent { get; set; }
    public const int MaximumArchiveDays = 3650;
    public int MissingImageRetentionDays { get; set; } = 7;

    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WallpaperChanger");
    public static string FilePath => Path.Combine(DirectoryPath, "settings.json");

    public static Settings Load()
    {
        if (!File.Exists(FilePath)) return new();
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new();
        settings.Folders = (settings.Folders ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        settings.IntervalSeconds = Math.Clamp(settings.IntervalSeconds, 10, 604800);
        settings.MinimumWidthPercent = Math.Clamp(settings.MinimumWidthPercent, 0, MaximumSizePercent);
        settings.MinimumHeightPercent = Math.Clamp(settings.MinimumHeightPercent, 0, MaximumSizePercent);
        settings.MissingImageRetentionDays = Math.Clamp(settings.MissingImageRetentionDays, 1, MaximumArchiveDays);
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
