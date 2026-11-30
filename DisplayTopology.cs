using System.Runtime.InteropServices;

namespace WallpaperChanger;

internal static class DisplayTopology
{
    private const int GetDeviceInterfaceName = 1;
    private const int Active = 1;
    private static readonly IntPtr PerMonitorDpiAware = new(-3);
    private static readonly int MonitorInfoSize = Marshal.SizeOf<MonitorInfo>();
    private static readonly int DisplayDeviceSize = Marshal.SizeOf<DisplayDevice>();

    // Revalidate device identities and bounds through USER32 without asking the
    // desktop wallpaper service to enumerate the same monitors a second time.
    public static bool Matches(IReadOnlyList<WallpaperMonitor> expected)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393)) return false;
        // IDesktopWallpaper reports physical pixels, including on mixed-DPI desktops.
        var previousDpi = SetThreadDpiAwarenessContext(PerMonitorDpiAware);
        if (previousDpi == IntPtr.Zero) return false;
        try { return MatchesPhysicalDisplays(expected); }
        finally { SetThreadDpiAwarenessContext(previousDpi); }
    }

    private static bool MatchesPhysicalDisplays(IReadOnlyList<WallpaperMonitor> expected)
    {
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var enumerated = EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (handle, _, _, _) =>
        {
            var info = new MonitorInfo { Size = MonitorInfoSize };
            if (!GetMonitorInfo(handle, ref info)) return false;

            var bounds = Rectangle.FromLTRB(info.Bounds.Left, info.Bounds.Top, info.Bounds.Right, info.Bounds.Bottom);
            var found = false;
            var device = new DisplayDevice { Size = DisplayDeviceSize };
            for (uint index = 0; EnumDisplayDevices(info.DeviceName, index, ref device, GetDeviceInterfaceName); index++)
            {
                if ((device.StateFlags & Active) == 0) continue;
                if (!expected.Any(monitor => monitor.Bounds == bounds
                    && string.Equals(monitor.Id, device.Id, StringComparison.OrdinalIgnoreCase))
                    || !matched.Add(device.Id)) return false;
                found = true;
            }
            return found;
        }, IntPtr.Zero);
        return enumerated && matched.Count == expected.Count;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public MonitorRect Bounds, WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string RegistryKey;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool MonitorCallback(IntPtr monitor, IntPtr deviceContext, IntPtr bounds, IntPtr data);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr deviceContext, IntPtr clipRect, MonitorCallback callback, IntPtr data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string deviceName, uint index, ref DisplayDevice device, uint flags);
}
