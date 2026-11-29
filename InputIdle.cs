using System.Runtime.InteropServices;

namespace WallpaperChanger;

internal static class InputIdle
{
    public const int RequiredSeconds = 30;

    public static bool CanRotate()
    {
        var input = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref input) && HasBeenIdle(Environment.TickCount, input.Tick);
    }

    internal static bool HasBeenIdle(int now, uint lastInput) =>
        unchecked(now - (int)lastInput) >= RequiredSeconds * 1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Tick;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo input);
}
