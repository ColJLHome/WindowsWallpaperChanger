using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace WallpaperChanger;

internal static class FullscreenWindows
{
    // Enumerate all visible windows, since a game on a second monitor need not
    // be the foreground window. Cloaked windows belong to another virtual desktop.
    public static HashSet<string> CoveredMonitors(IReadOnlyList<WallpaperMonitor> monitors)
    {
        var covered = new HashSet<string>();
        if (!EnumWindows((window, _) =>
        {
            if (!TryGetAppBounds(window, out var bounds)) return true;
            foreach (var monitor in monitors)
                if (Covers(bounds, monitor.Bounds)) covered.Add(monitor.Id);
            return true;
        }, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return covered;
    }

    internal static bool TryGetAppBounds(IntPtr window, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        if (!IsWindowVisible(window) || IsIconic(window)) return false;
        // Layered, click-through overlays (cursor highlights, HUDs, etc.) can
        // span the whole desktop without representing a fullscreen application.
        const long clickThroughOverlay = 0x00080000L | 0x00000020L; // WS_EX_LAYERED | WS_EX_TRANSPARENT
        var style = IntPtr.Size == 8 ? GetWindowLongPtr(window, -20).ToInt64() : GetWindowLong(window, -20);
        if ((style & clickThroughOverlay) == clickThroughOverlay) return false;
        var className = new StringBuilder(256);
        GetClassName(window, className, className.Capacity);
        if (className.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        if (DwmGetCloaked(window, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        // DWM bounds exclude the invisible resize border and use physical pixels,
        // matching IDesktopWallpaper monitor rectangles on mixed-DPI desktops.
        if (DwmGetBounds(window, 9, out var rect, Marshal.SizeOf<MonitorRect>()) != 0
            && !GetWindowRect(window, out rect)) return false;
        bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        return true;
    }

    internal static bool Covers(Rectangle window, Rectangle monitor) =>
        monitor.Width > 0 && monitor.Height > 0 && window.Contains(monitor);

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out MonitorRect rect);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetBounds(IntPtr window, int attribute, out MonitorRect rect, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetCloaked(IntPtr window, int attribute, out int cloaked, int size);
}
