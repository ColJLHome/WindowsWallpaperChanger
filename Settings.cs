using System.Text.Json;

namespace WallpaperChanger;

internal sealed class Settings
{
    public List<string> Folders { get; set; } = [];
    public int IntervalSeconds { get; set; } = 300;
    public bool IncludeSubfolders { get; set; } = true;

    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WallpaperChanger");
    public static string FilePath => Path.Combine(DirectoryPath, "settings.json");

    public static Settings Load()
    {
        if (!File.Exists(FilePath)) return new();
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new();
        settings.Folders = (settings.Folders ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        settings.IntervalSeconds = Math.Clamp(settings.IntervalSeconds, 10, 604800);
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
