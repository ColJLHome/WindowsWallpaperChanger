using System.Diagnostics;

namespace WallpaperChanger;

internal static class BackgroundPriority
{
    public static void Update(bool settingsVisible)
    {
        using var process = Process.GetCurrentProcess();
        var priority = settingsVisible ? ProcessPriorityClass.Normal : ProcessPriorityClass.Idle;
        if (process.PriorityClass != priority) process.PriorityClass = priority;
    }
}
