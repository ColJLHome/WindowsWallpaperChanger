<img src="assets/icon.svg" width="64" height="64" alt="">

# WallpaperChanger

A native Windows tray app that rotates a different wallpaper on each active monitor, using images from local folders and UNC network shares.

## Run

Requires Windows 10/11 (or Windows Server with a desktop session) and the .NET 10 Desktop Runtime. To build from source, install the .NET 10 SDK:

```powershell
dotnet build -c Release
dotnet run -c Release
```

The first launch opens settings on **File locations**. Click **Add folder…** to pick a folder from a tree of your drives, Pictures, Desktop and network shares already in use, or type a local path or UNC share such as `\\nas\photos` into its address box and press Enter. Folders load in the background, so a slow share never freezes the window. Choose whether to include subfolders there. Each folder has a tickbox: untick it to stop using its images without removing it from the list, and tick it again to bring them back. Ticking or unticking a saved folder takes effect immediately, without **Save settings**, and leaves the current wallpapers in place until the next change. Set the rotation interval on **Image size**, then click **Save settings** to save all tabs and start a fresh rotation. JPG, JPEG, PNG, and BMP images are supported.

Single-click the painting-in-a-frame tray icon to change wallpapers, or double-click it to open settings. On the **System tray** tab, assign **Change wallpapers**, **Open settings**, or **Do nothing** to either gesture. Tick **Minimize to system tray** and save to make the Minimize button hide the settings window from the taskbar. The right-click menu offers **Open settings**, **Change wallpapers now**, and **Exit**. Closing settings keeps the app running. Windows may place the icon in the tray overflow menu.

Right-click the tray icon and choose **Delete current wallpaper…** to see the wallpapers Windows currently reports for your monitors. Select a monitor to see its image preview and full source path, then click **Delete file…** and confirm. This deletes the original file, using the Windows Recycle Bin where supported; Windows may ask about permanent deletion on network shares or other locations that cannot recycle files. Cancel either confirmation to keep the file. Unreadable previews disable deletion. Rotation pauses while this window is open so you can check the image. After closing it, the app tries to replace deleted images on the affected monitors, preserving other monitors and fullscreen pauses. If no qualifying replacement is available, the existing desktop image remains until a later successful rotation. Deleted paths are excluded from rotation for the rest of the session, including stale background scan results.

While settings are hidden or minimised and the wallpaper deletion window is closed, the process runs at **Idle**, Windows' lowest process priority. Opening settings or the deletion window restores **Normal** priority. This also lowers the CPU priority of background folder scans.

When an automatic wallpaper change is due and no monitor is covered by a fullscreen app, it waits for 30 seconds without keyboard or mouse input. While a fullscreen app covers a monitor, uncovered monitors rotate on schedule even during keyboard or mouse activity. The next interval starts after the rotation runs. **Change wallpapers now** skips the input wait and still respects fullscreen protection.

The app copies images from UNC shares and mapped network drives into a local staging folder before applying them. If a share times out or a copy fails, that monitor keeps its current wallpaper. Copies in use are retained and old unused copies are cleaned up during later rotations.

At each rotation, monitors covered by visible fullscreen or borderless fullscreen windows keep their current wallpaper, including when using **Change wallpapers now**. Other monitors continue rotating and avoid reusing the paused monitors' images. Detection checks all visible, non-minimised windows on the current virtual desktop, so a game on another monitor is protected even when it does not have keyboard focus. A window spanning several monitors protects each monitor it fully covers. Ordinary maximised windows that leave room for the taskbar do not pause rotation. Rotation resumes at the next scheduled change after the fullscreen window closes or minimises. This reduces interference but cannot guarantee stutter-free games: Windows itself performs wallpaper rendering and Idle priority does not eliminate disk or GPU activity.

Under **Image size**, set **Width (%)** and **Height (%)**, then click **Save settings** to rescan and apply the filter. Each percentage is relative to the resolution of the monitor receiving the image: `50` for both dimensions on a 3840 × 2160 screen requires at least 1920 × 1080 pixels; `100` requires the full monitor resolution. An image larger than the monitor is measured after it is scaled down to fit, so a 6000 × 4000 photo on a 16:9 4K screen counts as 3240 × 2160 (84% of the width). Images are never enlarged for this check. An image must meet both limits for its assigned monitor, including exact matches. Set either percentage to `0` to disable that dimension's limit; the maximum is `100`. These settings replace the earlier pixel thresholds; enter your desired percentages when updating from that version. Smaller images are excluded from rotation without deleting or moving the original files. The folder list counts images qualifying for at least one active monitor and reports images below the minimum size or unreadable; hover over a row to see its full details. If no distinct qualifying image can be assigned to every monitor, existing wallpapers stay in place. Connecting a monitor or changing its resolution triggers a rescan.

The icon becomes an amber circle if a selected folder cannot be read or some of its subfolders have errors. A slow scan is shown as **Scanning**, rather than reported as unavailable after five seconds. Scans continue in the background and publish partial results; progress is checked every five seconds without delaying scheduled changes or **Change wallpapers now**, while completed locations are rescanned every 30 seconds. Rotation starts as soon as a progress check finds enough distinct qualifying images for all rotating monitors, then follows the configured interval while scanning continues. Available images continue to rotate, including images found in a partially readable folder. Empty but accessible folders are not connection failures. At most one scan runs per location, even if a network request stalls.

Select a folder and click **Folder details…** (or double-click its row) to see its latest diagnostic snapshot. Details include the process account and elevation, mapped-drive/UNC path, root access, elapsed time, folders and images checked, current operation, and up to 20 exact error paths with Windows/HRESULT codes. **Copy details** copies the report for troubleshooting. A mapped drive available in Explorer may be absent from an elevated app's session; the diagnostic report shows what this app can see.

For a read-only diagnostic snapshot without changing settings or wallpapers, run `WallpaperChanger.exe --diagnose-folder "Z:\lt" "C:\path\to\report.txt"`. This separate diagnostic process captures up to five seconds of scan progress and exits; the tray app's scan runs independently.

Wallpapers are chosen without duplicates across monitors. If there are fewer distinct image paths than active monitors, existing wallpapers stay in place and settings explains the shortage. Duplicated image content under different filenames is treated as separate images. Unreadable or invalid image files produce a status message. Monitor connections are rediscovered on every rotation. The app uses the Windows [IDesktopWallpaper API](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-idesktopwallpaper).

Settings are saved atomically in `%LOCALAPPDATA%\WallpaperChanger\settings.json`. Network locations use your signed-in Windows credentials; configure share access in Windows first. The app runs without administrator privileges and allows one instance per session.

The SQLite catalog at `%LOCALAPPDATA%\WallpaperChanger\images.db` stores image paths and dimensions by configured location. The app uses saved entries during background scans and reuses dimensions when a file's size and modification time match. A scan archives missing images from folders it could verify, and archived images are excluded from rotation. If an image returns, the app restores its entry. Set **Keep missing images** in settings to choose how many days an archive entry is kept before removal. The default is seven days, measured from when the image was first marked missing. Cleanup only removes catalog entries.

This is a background app in your signed-in desktop session. Windows services run outside the interactive desktop and cannot provide its tray UI. On **System tray**, click **Run at login: Off** to enable automatic startup for your Windows account. The button changes to **Run at login: On**. Click it again to disable startup. This takes effect immediately, independently of **Save settings**, and requires no administrator access. The app registers its current executable under the current user's [Windows Run key](https://learn.microsoft.com/en-us/windows/win32/setupapi/run-and-runonce-registry-keys). Keep the app at that location, or enable startup again after moving it. Startup remains off until you enable it. Shortcuts you created manually in the Startup folder must be removed separately.

## Publish a standalone executable

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

Run `publish\WallpaperChanger.exe`. This bundles the runtime.

Click-through layered overlays, such as cursor highlights and game HUDs, are excluded from fullscreen detection even when their window spans the whole desktop. The underlying fullscreen game still pauses its own monitor.

## Verify

```powershell
dotnet build -c Release
$test = Start-Process .\bin\Release\net10.0-windows\WallpaperChanger.exe -ArgumentList '--self-test' -Wait -PassThru
if ($test.ExitCode -ne 0) { throw 'Self-test failed' }
Get-Content "$env:TEMP\WallpaperChanger-self-test.txt"
```

The self-test checks folder scanning, missing locations, unique image selection, read-only COM monitor enumeration, icon creation, and settings-window rendering. Monitor enumeration errors fail the test. It does not change the desktop wallpaper or saved settings. Its window preview is saved to `%TEMP%\WallpaperChanger-settings.png`.

Manual acceptance: add enough real images for all monitors, save, confirm distinct wallpapers, shorten the interval, disconnect a configured share and confirm the amber icon, then reconnect and confirm recovery. Actual wallpaper changes and network disconnect/reconnect require this manual check.
