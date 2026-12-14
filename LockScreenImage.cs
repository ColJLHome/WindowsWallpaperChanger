using System.Runtime.InteropServices;

namespace WallpaperChanger;

// Sets the Windows lock screen picture, which Windows also shows behind the
// sign-in screen unless that is turned off in Settings > Personalisation >
// Lock screen. Uses the WinRT LockScreen class through plain COM so the app
// keeps its existing target framework and output folder.
internal static class LockScreenImage
{
    private static readonly Guid LockScreenStatics = new("3ee9d3ad-b607-40ae-b426-7631d9821269");
    private static readonly Guid RandomAccessStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    // Windows copies the picture into its own store before this returns, so
    // the file can be deleted afterwards. Run off the UI thread.
    public static void Set(string path)
    {
        var statics = ActivationFactory<ILockScreenStatics>("Windows.System.UserProfile.LockScreen", LockScreenStatics);
        IntPtr stream = IntPtr.Zero;
        try
        {
            var iid = RandomAccessStream;
            Marshal.ThrowExceptionForHR(CreateRandomAccessStreamOnFile(path, 0, ref iid, out stream));
            var operation = (IAsyncInfo)statics.SetImageStreamAsync(stream);
            try { Wait(operation); }
            finally { Marshal.ReleaseComObject(operation); }
        }
        finally
        {
            if (stream != IntPtr.Zero) Marshal.Release(stream);
            Marshal.ReleaseComObject(statics);
        }
    }

    private static void Wait(IAsyncInfo operation)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (true)
        {
            switch (operation.Status)
            {
                case 0: // Started
                    if (DateTime.UtcNow > deadline)
                    {
                        operation.Cancel();
                        throw new TimeoutException("Windows did not finish setting the lock screen picture.");
                    }
                    Thread.Sleep(20);
                    continue;
                case 1: return; // Completed
                case 2: throw new OperationCanceledException("Windows cancelled setting the lock screen picture.");
                default: Marshal.ThrowExceptionForHR(operation.ErrorCode); throw new IOException("Windows could not set the lock screen picture.");
            }
        }
    }

    private static T ActivationFactory<T>(string className, Guid iid)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(className, className.Length, out var name));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, ref iid, out var factory));
            try { return (T)Marshal.GetObjectForIUnknown(factory); }
            finally { Marshal.Release(factory); }
        }
        finally { WindowsDeleteString(name); }
    }

    // IInspectable's three methods come before each interface's own.
    [ComImport, Guid("3ee9d3ad-b607-40ae-b426-7631d9821269"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILockScreenStatics
    {
        void GetIids();
        void GetRuntimeClassName();
        void GetTrustLevel();
        IntPtr OriginalImageFile();
        IntPtr GetImageStream();
        IntPtr SetImageFileAsync(IntPtr file);
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object SetImageStreamAsync(IntPtr stream);
    }

    [ComImport, Guid("00000036-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAsyncInfo
    {
        void GetIids();
        void GetRuntimeClassName();
        void GetTrustLevel();
        uint Id { get; }
        int Status { get; }
        int ErrorCode { get; }
        void Cancel();
        void Close();
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);
    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);
    [DllImport("shcore.dll", CharSet = CharSet.Unicode)]
    private static extern int CreateRandomAccessStreamOnFile(string path, int accessMode, ref Guid iid, out IntPtr stream);
}
