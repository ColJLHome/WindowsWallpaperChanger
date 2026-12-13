using System.Runtime.InteropServices;

namespace WallpaperChanger;

// Nobody sees a wallpaper change while the session is locked or disconnected,
// or while Windows has turned the displays off. Each change still costs the
// full re-theme, so scheduled changes wait until the desktop is visible again.
internal sealed class ScreenVisibility : NativeWindow, IDisposable
{
    private static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
    private readonly IntPtr notification;
    private readonly bool sessionNotifications;
    public event Action? Changed;
    private bool displayOff;
    internal bool DisplayStateKnown { get; private set; }

    public ScreenVisibility()
    {
        CreateHandle(new CreateParams());
        // Windows sends the current state straight away, then every change.
        var setting = ConsoleDisplayState;
        notification = RegisterPowerSettingNotification(Handle, ref setting, 0);
        sessionNotifications = WTSRegisterSessionNotification(Handle, 0);
    }

    // Returns why the desktop cannot be seen, or null when it can.
    public string? HiddenReason()
    {
        if (displayOff) return "the displays are off";
        return SessionState() switch
        {
            (Active: false, _) => "this session is disconnected",
            (_, Locked: true) => "the computer is locked",
            _ => null,
        };
    }

    internal static (bool Active, bool Locked) SessionState()
    {
        const int SessionInfoEx = 25, CurrentSession = -1;
        if (!WTSQuerySessionInformation(IntPtr.Zero, CurrentSession, SessionInfoEx, out var buffer, out var bytes) || buffer == IntPtr.Zero)
            return (true, false);
        try
        {
            // WTSINFOEXW: Level, then the 8-byte aligned WTSINFOEX_LEVEL1_W:
            // SessionId at 8, SessionState at 12, SessionFlags at 16.
            if (bytes < 20 || Marshal.ReadInt32(buffer) != 1) return (true, false);
            const int Active = 0, Locked = 0;
            return (Marshal.ReadInt32(buffer, 12) == Active, Marshal.ReadInt32(buffer, 16) == Locked);
        }
        finally { WTSFreeMemory(buffer); }
    }

    protected override void WndProc(ref Message m)
    {
        const int PowerBroadcast = 0x0218, PowerSettingChange = 0x8013;
        if (m.Msg == PowerBroadcast && m.WParam == PowerSettingChange && m.LParam != IntPtr.Zero
            && Marshal.PtrToStructure<Guid>(m.LParam) == ConsoleDisplayState)
        {
            // POWERBROADCAST_SETTING: Guid, DataLength, then the state. 0 means off; 2 is dimmed but visible.
            displayOff = Marshal.ReadInt32(m.LParam, 20) == 0;
            DisplayStateKnown = true;
            Changed?.Invoke();
        }
        if (m.Msg == 0x02B1) Changed?.Invoke(); // WM_WTSSESSION_CHANGE
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (notification != IntPtr.Zero) UnregisterPowerSettingNotification(notification);
        if (sessionNotifications) WTSUnRegisterSessionNotification(Handle);
        DestroyHandle();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
    [DllImport("wtsapi32.dll")]
    private static extern bool WTSRegisterSessionNotification(IntPtr window, int flags);
    [DllImport("wtsapi32.dll")]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr window);
}
