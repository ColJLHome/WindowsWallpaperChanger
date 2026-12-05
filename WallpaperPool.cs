namespace WallpaperChanger;

internal sealed class WallpaperPool
{
    private readonly Dictionary<string, Size> sizes;
    private readonly string[] paths;

    public WallpaperPool(IReadOnlyList<FolderResult> folders)
    {
        sizes = new(folders.Sum(folder => folder.Images.Length), StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
            foreach (var path in folder.Images)
                if (folder.ImageSizes.TryGetValue(path, out var size)) sizes[path] = size;
                else sizes.TryAdd(path, Size.Empty);
        paths = sizes.Keys.ToArray();
    }

    public bool Contains(string path) => sizes.ContainsKey(path);

    public int CountAvailable(IReadOnlySet<string> excluded) =>
        paths.Length - excluded.Count(sizes.ContainsKey);

    public List<string> Choose(IReadOnlyList<WallpaperMonitor> monitors, int widthPercent, int heightPercent,
        IReadOnlyDictionary<string, string> previous, IReadOnlySet<string> excluded)
    {
        if (paths.Length < monitors.Count) return [];

        // Most collections have plenty of eligible paths. Try random picks first,
        // then use complete matching if the filters or exclusions make that hard.
        var chosen = new List<string>(monitors.Count);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < monitors.Count; index++)
        {
            var monitor = monitors[index];
            previous.TryGetValue(monitor.Id, out var old);
            for (var attempt = 0; attempt < 16; attempt++)
            {
                var path = paths[Random.Shared.Next(paths.Length)];
                if (excluded.Contains(path) || string.Equals(path, old, StringComparison.OrdinalIgnoreCase)
                    || !WallpaperSelection.MeetsMinimum(sizes[path], monitor, widthPercent, heightPercent)
                    || !used.Add(path)) continue;
                chosen.Add(path);
                break;
            }

            if (chosen.Count == index) break;
        }

        return chosen.Count == monitors.Count ? chosen : WallpaperSelection.ChooseForMonitors(
            paths.Where(path => !excluded.Contains(path)), sizes, monitors, widthPercent, heightPercent, previous);
    }
}
