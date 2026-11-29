<img src="assets/icon.svg" width="64" height="64" alt="">

# WallpaperChanger

A native Windows tray app that rotates a different wallpaper on each active monitor, using images from local folders and UNC network shares.

## Run

Requires Windows 10/11 (or Windows Server with a desktop session) and the .NET 10 Desktop Runtime. To build from source, install the .NET 10 SDK:

```powershell
dotnet build -c Release
dotnet run -c Release
```

The first launch opens settings. Add folders with **Browse…**, or enter a local path or UNC share such as `\\nas\photos` with **Add network / path…**. Set the interval in seconds, choose whether to include subfolders, and click **Save settings**. Saving starts a fresh wallpaper rotation. JPG, JPEG, PNG, and BMP images are supported.

Left-click the painting-in-a-frame tray icon to open settings. Closing the window keeps the app running; right-click the tray icon for **Change wallpapers now** or **Exit**. Windows may place the icon in the tray overflow menu.

While settings are hidden or minimised, the process runs at **Idle**, Windows' lowest process priority. Opening settings restores **Normal** priority. This also lowers the CPU priority of background folder scans.

At each rotation, monitors covered by visible fullscreen or borderless fullscreen windows keep their current wallpaper, including when using **Change wallpapers now**. Other monitors continue rotating and avoid reusing the paused monitors' images. Detection checks all visible, non-minimised windows on the current virtual desktop, so a game on another monitor is protected even when it does not have keyboard focus. A window spanning several monitors protects each monitor it fully covers. Ordinary maximised windows that leave room for the taskbar do not pause rotation. Rotation resumes at the next scheduled change after the fullscreen window closes or minimises. This reduces interference but cannot guarantee stutter-free games: Windows itself performs wallpaper rendering and Idle priority does not eliminate disk or GPU activity.

Click-through layered overlays, such as cursor highlights and game HUDs, are excluded from fullscreen detection even when their window spans the whole desktop. The underlying fullscreen game still pauses its own monitor.

The icon becomes an amber circle if any selected folder cannot be read, including inaccessible subfolders. Locations are checked every 30 seconds, with a five-second response limit for each scan. Available images continue to rotate while unavailable locations are retried. Empty but accessible folders are not connection failures. Folder scans run off the UI thread; an unresponsive network request is retained until it completes, rather than launching repeated requests to the same share.

Wallpapers are chosen without duplicates across monitors. If there are fewer distinct image paths than active monitors, existing wallpapers stay in place and settings explains the shortage. Duplicated image content under different filenames is treated as separate images. Unreadable or invalid image files produce a status message. Monitor connections are rediscovered on every rotation. The app uses the Windows [IDesktopWallpaper API](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-idesktopwallpaper).

Settings are saved atomically in `%LOCALAPPDATA%\WallpaperChanger\settings.json`. Network locations use your signed-in Windows credentials; configure share access in Windows first. The app runs without administrator privileges and allows one instance per session.

This is a background app in your signed-in desktop session. Windows services run outside the interactive desktop and cannot provide its tray UI. To start at sign-in, publish the app, run `shell:startup` from the Windows Run dialog, and add a shortcut to the published executable. Startup is opt-in.

## Publish a standalone executable

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

Run `publish\WallpaperChanger.exe`. This bundles the runtime.

## Verify

```powershell
dotnet build -c Release
$test = Start-Process .\bin\Release\net10.0-windows\WallpaperChanger.exe -ArgumentList '--self-test' -Wait -PassThru
if ($test.ExitCode -ne 0) { throw 'Self-test failed' }
Get-Content "$env:TEMP\WallpaperChanger-self-test.txt"
```

The self-test checks folder scanning, missing locations, unique image selection, read-only COM monitor enumeration, icon creation, and settings-window rendering. It explicitly records a skip if the host does not support COM monitor queries (for example, a restricted or virtual desktop). It does not change the desktop wallpaper or saved settings. Its window preview is saved to `%TEMP%\WallpaperChanger-settings.png`.

Manual acceptance: add enough real images for all monitors, save, confirm distinct wallpapers, shorten the interval, disconnect a configured share and confirm the amber icon, then reconnect and confirm recovery. Actual wallpaper changes and network disconnect/reconnect require this manual check.
