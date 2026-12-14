<img src="assets/icon.svg" width="64" height="64" alt="">

# WallpaperChanger

A native Windows tray app that rotates a different wallpaper on each monitor, using images from local folders and network shares. It stays out of the way: it pauses for fullscreen games, waits until you stop typing, and runs at Windows' lowest process priority in the background.

![Settings window showing the current wallpaper on three monitors and the File locations tab](docs/screenshots/settings-file-locations.png)

## Install

1. Download **WallpaperChanger.exe** from the [latest release](https://github.com/ColJLHome/WindowsWallpaperChanger/releases/latest). It is a single self-contained file, so you don't need to install .NET.
2. Move it somewhere permanent, for example a `WallpaperChanger` folder in your Documents or `%LOCALAPPDATA%\Programs`. If you turn on **Run at login**, Windows starts the app from this location.
3. Double-click it. The app isn't code-signed, so Windows SmartScreen may say *Windows protected your PC*. Click **More info**, then **Run anyway**.
4. Settings opens on **File locations**. Click **Add folder…**, choose a folder of images, and click **Save settings**.
5. To start the app automatically, open the **System tray** tab and click **Run at login: Off** so it changes to **On**.

Requires Windows 10 or 11 (64-bit). No administrator access is needed.

### Update

Exit the app (right-click the tray icon, then **Exit**), replace `WallpaperChanger.exe` with the new download, and run it again. Your settings are kept.

### Uninstall

1. On the **System tray** tab, set **Run at login** to **Off**.
2. Right-click the tray icon and choose **Exit**.
3. Delete `WallpaperChanger.exe`, and delete the `%LOCALAPPDATA%\WallpaperChanger` folder to remove your settings and image catalog.

## Using the app

### Tray icon

Single-click the painting-in-a-frame tray icon to change wallpapers, or double-click it to open settings. The right-click menu offers **Open settings**, **Change wallpapers now**, **Delete current wallpaper…** and **Exit**. Closing the settings window keeps the app running. Windows may put the icon in the tray overflow menu.

### File locations

Click **Add folder…** to pick a folder from a tree of your drives, Pictures, Desktop and network shares already in use, or type a local path or UNC share such as `\\nas\photos` and press Enter. JPG, JPEG, PNG and BMP images are supported, and **Include subfolders** controls whether subfolders are searched.

Each folder has a tickbox. Untick it to stop using its images without removing it from the list, and tick it again to bring them back. This takes effect immediately, without **Save settings**, and leaves the current wallpapers in place until the next change.

**Skip .imageviewer-thumbnails folders** is on by default, including after an upgrade. It skips these generated preview folders during recursive scans. A thumbnail folder you add directly is always scanned. Untick the option and save to include them all.

Folders load in the background, so a slow share never freezes the window. A slow scan shows as **Scanning**. If a folder can't be read, or some of its subfolders have errors, the tray icon turns into an amber circle. Select a folder and click **Folder details…** (or double-click its row) to see a diagnostic report, including the exact paths and Windows error codes for any failures. **Copy details** copies it for troubleshooting.

Network locations use your signed-in Windows credentials, so set up share access in Windows first. Images on network shares are copied to a local staging folder before they are applied. If a share times out, that monitor keeps its current wallpaper.

### Lock screen

![Lock screen tab](docs/screenshots/settings-lock-screen.png)

The lock screen has its own list of folders, separate from your desktop wallpapers. Add folders here the same way as under **File locations**, then click **Save settings**. The app picks a new picture when it starts, each time you unlock the computer, and whenever you click **Change lock screen now**. It never shows the same picture twice in a row.

Windows also shows the lock screen picture behind the sign-in screen, unless **Show the lock screen background picture on the sign-in screen** is turned off in Windows Settings > Personalization > Lock screen. If your lock screen is set to Windows spotlight and the app's pictures don't appear, change **Personalize your lock screen** to **Picture**.

**Include subfolders**, **Skip .imageviewer-thumbnails folders** and the **Image size** minimums apply to these folders too, with sizes measured against your main monitor. Leave the list empty, or untick every folder, to stop changing the lock screen. The last picture stays until you choose another in Windows.

### Image size

![Image size tab](docs/screenshots/settings-image-size.png)

Set a minimum **Width (%)** and **Height (%)** relative to the monitor that receives the image. For example, `50` for both on a 3840 × 2160 screen requires at least 1920 × 1080 pixels, and `100` requires the full resolution. An image larger than the monitor is measured after it is scaled down to fit, so a 6000 × 4000 photo on a 16:9 4K screen counts as 3240 × 2160 (84% of the width). Images are never enlarged for this check. Set a value to `0` to remove that limit. Smaller images are skipped, not deleted or moved.

### Rotation

![Rotation tab](docs/screenshots/settings-rotation.png)

Choose how often the wallpapers change, in seconds (minimum 10).

The app prepares images shortly before the next change, allowing extra time for slower folders. **Change now** uses the current collection first and requests a background refresh afterwards. If the collection has too few images, the app checks again as the refresh finds more.

**Wait until there has been no keyboard or mouse input for … seconds** is on by default, with a 30-second wait. When a change is due, the app holds it until you have stopped typing and moving the mouse for that long. Untick it to change on schedule regardless of input, or type a different number of seconds. **Change now** and the tray icon's change action always happen straight away.

### Fullscreen apps and games

A monitor covered by a fullscreen or borderless fullscreen window keeps its current wallpaper, including when you use **Change wallpapers now**. Other monitors keep rotating and avoid reusing the paused monitors' images. Detection covers every visible window on the current virtual desktop, so a game on another monitor is protected even when it doesn't have keyboard focus. Ordinary maximised windows don't pause rotation, and click-through overlays such as cursor highlights and game HUDs are ignored. While a fullscreen app covers a monitor, uncovered monitors rotate on schedule without waiting for idle input.

This reduces interference but can't guarantee stutter-free games, because Windows itself renders the wallpaper.

### System tray

![System tray tab](docs/screenshots/settings-system-tray.png)

Assign **Change wallpapers**, **Open settings** or **Do nothing** to a single-click and a double-click on the tray icon. Tick **Minimize to system tray** to make the Minimize button hide the window from the taskbar. **Run at login** starts the app automatically for your Windows account and takes effect immediately. If you move the exe, turn it on again.

### Accent colour

![Accent colour tab](docs/screenshots/settings-accent-colour.png)

If Windows picks its accent colour from your wallpaper, each new colour makes Windows redraw every open window, which costs more CPU than the wallpaper change itself. Choose whether the accent follows every wallpaper, changes at most once an hour, or stays fixed.

### Delete current wallpaper

Right-click the tray icon and choose **Delete current wallpaper…** to see the images on each monitor with a preview and full path. **Delete file…** sends the original to the Recycle Bin where Windows supports it, after you confirm. Rotation pauses while this window is open, and afterwards the app replaces the deleted images on the affected monitors.

### Rearrange monitors

The thumbnails at the top of the settings window show the current wallpaper on each monitor. Drag them to match how your monitors are physically arranged.

## How it behaves

- Wallpapers are never duplicated across monitors. If there aren't enough qualifying images for every monitor, the current wallpapers stay in place and settings explains why.
- In the background, the app runs at **Idle** priority, Windows' lowest. Opening settings restores normal priority.
- Monitors are rediscovered at every change, and connecting a monitor or changing its resolution triggers a rescan.
- Only one copy runs per Windows session.
- Settings are saved in `%LOCALAPPDATA%\WallpaperChanger\settings.json`. A SQLite catalog (`images.db`) in the same folder remembers image sizes so rescans are quick. Images that disappear are kept in the catalog for the number of days set by **Keep missing images**, so a briefly unavailable share doesn't lose its history. Cleanup only removes catalog entries, never your files.
- The lock screen uses the Windows [LockScreen API](https://learn.microsoft.com/en-us/uwp/api/windows.system.userprofile.lockscreen). It doesn't need administrator rights, but a work or school policy that fixes the lock screen picture overrides it.
- The app uses the Windows [IDesktopWallpaper API](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-idesktopwallpaper). Run at login uses your account's [Run registry key](https://learn.microsoft.com/en-us/windows/win32/setupapi/run-and-runonce-registry-keys).

### Folder diagnostics from the command line

To capture a diagnostic report without changing settings or wallpapers:

```powershell
WallpaperChanger.exe --diagnose-folder "\\nas\photos" "$env:TEMP\wallpaper-diagnostics.txt"
```

This runs separately from the tray app, records up to five seconds of scan progress, and exits.

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download), then:

```powershell
dotnet build -c Release
dotnet run -c Release
```

To build the single-file executable that is attached to releases:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

The result is `publish\WallpaperChanger.exe`.

### Tests

```powershell
dotnet build -c Release
$test = Start-Process .\bin\Release\net10.0-windows\WallpaperChanger.exe -ArgumentList '--self-test' -Wait -PassThru
if ($test.ExitCode -ne 0) { throw 'Self-test failed' }
Get-Content "$env:TEMP\WallpaperChanger-self-test.txt"
```

The self-test covers folder scanning, image selection, monitor enumeration and settings-window rendering. It doesn't change your wallpaper, lock screen or saved settings. Real wallpaper changes and network disconnects still need a manual check.

### Screenshots

The README screenshots use made-up folders and generated images. To regenerate them:

```powershell
Start-Process .\bin\Release\net10.0-windows\WallpaperChanger.exe -ArgumentList '--screenshots','docs\screenshots' -Wait
```
