using System.Runtime.InteropServices;

namespace WallpaperChanger;

// Vtable order follows shobjidl_core.h. Only the prefix used by this app is declared.
[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDesktopWallpaper
{
    void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
    uint GetMonitorDevicePathCount();
    [PreserveSig]
    int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out MonitorRect rect);
    void SetBackgroundColor(uint color);
    uint GetBackgroundColor();
    void SetPosition(WallpaperFit position);
    WallpaperFit GetPosition();
}

[StructLayout(LayoutKind.Sequential)]
internal struct MonitorRect { public int Left, Top, Right, Bottom; }

internal sealed record WallpaperMonitor(string Id, int Width, int Height)
{
    public Rectangle Bounds { get; init; } = new(0, 0, Width, Height);
}

internal sealed class DesktopWallpaper : IDisposable
{
    private readonly IDesktopWallpaper desktop = (IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"), true)!)!;

    public List<WallpaperMonitor> Monitors()
    {
        var result = new List<WallpaperMonitor>();
        var count = desktop.GetMonitorDevicePathCount();
        for (uint i = 0; i < count; i++)
        {
            var id = desktop.GetMonitorDevicePathAt(i);
            var resultCode = desktop.GetMonitorRECT(id, out var rect);
            // Windows can retain disconnected monitor records. Some drivers return
            // E_FAIL with an empty rectangle instead of the documented S_FALSE.
            if (resultCode == 1 || (resultCode == unchecked((int)0x80004005)
                && rect.Left == 0 && rect.Top == 0 && rect.Right == 0 && rect.Bottom == 0)) continue;
            Marshal.ThrowExceptionForHR(resultCode);
            if (rect.Right > rect.Left && rect.Bottom > rect.Top)
                result.Add(new(id, rect.Right - rect.Left, rect.Bottom - rect.Top)
                { Bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom) });
        }
        return result;
    }

    public void Set(string monitor, string image) => desktop.SetWallpaper(monitor, image);

    // One call for every monitor: Windows re-themes once instead of once per monitor.
    public void SetSpanned(string image)
    {
        if (desktop.GetPosition() != WallpaperFit.Span) desktop.SetPosition(WallpaperFit.Span);
        desktop.SetWallpaper(null, image);
    }

    public WallpaperFit Position
    {
        get => desktop.GetPosition();
        set { if (desktop.GetPosition() != value) desktop.SetPosition(value); }
    }

    public Color BackgroundColor
    {
        get { var c = desktop.GetBackgroundColor(); return Color.FromArgb((int)(c & 0xFF), (int)((c >> 8) & 0xFF), (int)((c >> 16) & 0xFF)); }
    }
    public string Get(string monitor) => desktop.GetWallpaper(monitor);
    public void Dispose() => Marshal.ReleaseComObject(desktop);
}

internal static class WallpaperSelection
{
    // Percentages compare the image as Fit shows it, without enlarging: an image
    // that already fits on the monitor is measured at its own size, and a larger
    // one is measured after it is scaled down to fit.
    public static bool MeetsMinimum(Size image, WallpaperMonitor monitor, int widthPercent, int heightPercent)
    {
        if (widthPercent <= 0 && heightPercent <= 0) return true;
        if (image.Width <= 0 || image.Height <= 0 || monitor.Width <= 0 || monitor.Height <= 0) return false;
        long imageWidth = image.Width, imageHeight = image.Height, screenWidth = monitor.Width, screenHeight = monitor.Height;
        if (imageWidth <= screenWidth && imageHeight <= screenHeight)
            return imageWidth * 100 >= screenWidth * widthPercent && imageHeight * 100 >= screenHeight * heightPercent;
        // Compare aspect ratios without division: wider than the screen fills its width.
        return imageWidth * screenHeight >= imageHeight * screenWidth
            ? widthPercent <= 100 && imageHeight * screenWidth * 100 >= screenHeight * imageWidth * heightPercent
            : heightPercent <= 100 && imageWidth * screenHeight * 100 >= screenWidth * imageHeight * widthPercent;
    }

    // Match images to monitors, reassigning earlier choices when a larger screen
    // needs an image that a smaller screen could replace with another candidate.
    public static List<string> ChooseForMonitors(IEnumerable<string> images, IReadOnlyDictionary<string, Size> sizes,
        IReadOnlyList<WallpaperMonitor> monitors, int widthPercent, int heightPercent, IReadOnlyDictionary<string, string> previous)
    {
        var pool = images.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var candidates = monitors.Select(monitor =>
        {
            var eligible = pool.Where(path => (widthPercent == 0 && heightPercent == 0)
                || (sizes.TryGetValue(path, out var size) && MeetsMinimum(size, monitor, widthPercent, heightPercent))).ToArray();
            Random.Shared.Shuffle(eligible);
            previous.TryGetValue(monitor.Id, out var old);
            return eligible.OrderBy(path => string.Equals(path, old, StringComparison.OrdinalIgnoreCase)).ToArray();
        }).ToArray();
        var owners = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var chosen = new string[monitors.Count];
        bool Assign(int monitor, HashSet<string> visited)
        {
            foreach (var path in candidates[monitor])
            {
                if (!visited.Add(path)) continue;
                if (!owners.TryGetValue(path, out var owner) || Assign(owner, visited))
                {
                    owners[path] = monitor;
                    chosen[monitor] = path;
                    return true;
                }
            }
            return false;
        }
        foreach (var index in Enumerable.Range(0, monitors.Count).OrderBy(index => candidates[index].Length))
            if (!Assign(index, new HashSet<string>(StringComparer.OrdinalIgnoreCase))) return [];
        return chosen.ToList();
    }

}
