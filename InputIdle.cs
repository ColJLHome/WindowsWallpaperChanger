using System.Runtime.InteropServices;

namespace WallpaperChanger;

internal static class InputIdle
{
    public const int DefaultSeconds = 30;
    public const int MinimumSeconds = 1;
    public const int MaximumSeconds = 86400;

    public static bool CanRotate(int requiredSeconds)
    {
        var input = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref input) && HasBeenIdle(Environment.TickCount, input.Tick, requiredSeconds);
    }

    internal static bool HasBeenIdle(int now, uint lastInput, int requiredSeconds = DefaultSeconds) =>
        unchecked(now - (int)lastInput) >= requiredSeconds * 1000L;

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
