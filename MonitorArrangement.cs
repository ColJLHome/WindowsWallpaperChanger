namespace WallpaperChanger;

// The left-to-right order the user has dragged the monitor thumbnails into,
// remembered by monitor ID so it survives restarts and reconnections.
// Monitors never arranged follow Windows' own layout, after the arranged ones.
internal sealed class MonitorArrangement(string path)
{
    private List<string>? order;

    private List<string> Order
    {
        get
        {
            if (order != null) return order;
            try
            {
                order = File.Exists(path)
                    ? File.ReadAllLines(path).Select(line => line.Trim()).Where(line => line.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                    : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { order = []; }
            return order;
        }
    }

    public IReadOnlyList<WallpaperMonitor> Arrange(IReadOnlyList<WallpaperMonitor> monitors)
    {
        var saved = Order;
        int Rank(WallpaperMonitor monitor)
        {
            var index = saved.FindIndex(id => string.Equals(id, monitor.Id, StringComparison.OrdinalIgnoreCase));
            return index < 0 ? int.MaxValue : index;
        }
        return monitors.OrderBy(Rank).ThenBy(monitor => monitor.Bounds.X).ThenBy(monitor => monitor.Bounds.Y).ToArray();
    }

    // Monitors not connected right now keep their remembered place at the end.
    public void Save(IReadOnlyList<string> arranged)
    {
        var merged = arranged.Concat(Order.Where(id => !arranged.Contains(id, StringComparer.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        order = merged;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllLines(temporary, merged);
            File.Move(temporary, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
