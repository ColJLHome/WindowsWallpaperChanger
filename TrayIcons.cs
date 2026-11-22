using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace WallpaperChanger;

internal static class TrayIcons
{
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);

    public static Icon Create(bool warning)
    {
        using var bitmap = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (warning)
        {
            using var amber = new SolidBrush(Color.FromArgb(245, 166, 35));
            g.FillEllipse(amber, 3, 3, 26, 26);
        }
        else
        {
            using var frame = new SolidBrush(Color.FromArgb(163, 112, 65));
            g.FillRectangle(frame, 1, 3, 30, 26);
            g.FillRectangle(Brushes.Bisque, 4, 6, 24, 20);
            g.FillRectangle(Brushes.SkyBlue, 6, 8, 20, 16);
            g.FillEllipse(Brushes.LemonChiffon, 19, 10, 5, 5);
            g.FillPolygon(Brushes.DarkSeaGreen, [new(6, 23), new(13, 12), new(22, 23)]);
            g.FillPolygon(Brushes.SeaGreen, [new(13, 24), new(21, 16), new(26, 24)]);
        }
        var handle = bitmap.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }
}
