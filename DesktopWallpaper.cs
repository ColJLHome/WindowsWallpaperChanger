using System.Runtime.InteropServices;

namespace WallpaperChanger;

// Vtable order follows shobjidl_core.h. Only the prefix used by this app is declared.
[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDesktopWallpaper
{
    void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
    uint GetMonitorDevicePathCount();
    [PreserveSig]
    int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out MonitorRect rect);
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
        for (uint i = 0; i < desktop.GetMonitorDevicePathCount(); i++)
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
    public string Get(string monitor) => desktop.GetWallpaper(monitor);
    public void Dispose() => Marshal.ReleaseComObject(desktop);
}

internal static class WallpaperSelection
{
    public static List<string> Choose(IEnumerable<string> images, int count, IReadOnlyDictionary<string, string> previous, IReadOnlyList<string> monitors)
    {
        var pool = images.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Random.Shared.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pool));
        var chosen = new List<string>();
        for (var i = 0; i < count && pool.Count > 0; i++)
        {
            previous.TryGetValue(monitors[i], out var old);
            var index = pool.FindIndex(p => !string.Equals(p, old, StringComparison.OrdinalIgnoreCase));
            if (index < 0) index = 0;
            chosen.Add(pool[index]);
            pool.RemoveAt(index);
        }
        return chosen;
    }
}
