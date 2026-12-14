namespace WallpaperChanger;

internal static class SelfTests
{
    private sealed class ScanTestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ClickThroughTestOverlay : Form
    {
        protected override bool ShowWithoutActivation => true;

        public ClickThroughTestOverlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            Opacity = 0.01;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x00080000 | 0x00000020 | 0x08000000;
                return parameters;
            }
        }
    }

    public static void Run()
    {
        var passed = new List<string>();
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("FAILED: " + name);
            passed.Add(name);
        }

        var temporary = Path.Combine(Path.GetTempPath(), "WallpaperChanger-tests-" + Guid.NewGuid());
        var startupTestKey = @"Software\WallpaperChanger\Tests\" + Guid.NewGuid();
        Directory.CreateDirectory(temporary);
        try
        {
            using (var process = System.Diagnostics.Process.GetCurrentProcess())
            {
                var originalPriority = process.PriorityClass;
                try
                {
                    BackgroundPriority.Update(settingsVisible: false);
                    process.Refresh();
                    Check(process.PriorityClass == System.Diagnostics.ProcessPriorityClass.Idle, "Tray mode uses lowest process priority");
                    BackgroundPriority.Update(settingsVisible: true);
                    process.Refresh();
                    Check(process.PriorityClass == System.Diagnostics.ProcessPriorityClass.Normal, "Opening settings restores normal process priority");
                }
                finally { process.PriorityClass = originalPriority; }
            }
            var stagingDirectory = Path.Combine(temporary, "staging");
            var staging = new WallpaperStaging(stagingDirectory);
            var localSource = Path.Combine(temporary, "staging-fixture.png");
            File.WriteAllText(localSource, "wallpaper bytes");
            Check(!WallpaperStaging.NeedsCopy(localSource) && WallpaperStaging.NeedsCopy(@"\\server\share\image.png")
                && WallpaperStaging.NeedsCopy(@"\\?\UNC\server\share\image.png"), "Classify local and UNC paths for staging");
            var stagedImage = staging.CopyAsync(localSource).GetAwaiter().GetResult();
            Check(File.ReadAllText(stagedImage) == "wallpaper bytes" && new WallpaperStaging(stagingDirectory).OriginalPath(stagedImage, "any monitor") == localSource,
                "Keep the local image bytes and recover its original path after restart");
            File.SetLastWriteTimeUtc(stagedImage, DateTime.UtcNow.AddHours(-2));
            staging.Prune(new HashSet<string> { stagedImage });
            Check(File.Exists(stagedImage), "Keep an old staged copy while Windows is using it");
            staging.Prune(new HashSet<string>());
            Check(!File.Exists(stagedImage) && !File.Exists(stagedImage + ".source") && File.Exists(localSource),
                "Remove an unused staged copy and its metadata while preserving the source");
            File.Delete(localSource);
            Directory.Delete(stagingDirectory);

            // Spanned composites: one image covering every monitor, each slice fitted separately.
            var compositeFixtures = Directory.CreateDirectory(Path.Combine(temporary, "composite-fixtures")).FullName;
            string SolidImage(string name, int width, int height, Color left, Color right)
            {
                var file = Path.Combine(compositeFixtures, name);
                using var bitmap = new Bitmap(width, height);
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(left);
                    using var brush = new SolidBrush(right);
                    graphics.FillRectangle(brush, width / 2, 0, width - width / 2, height);
                }
                bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                return file;
            }
            bool Near(Color actual, Color expected) =>
                Math.Abs(actual.R - expected.R) < 24 && Math.Abs(actual.G - expected.G) < 24 && Math.Abs(actual.B - expected.B) < 24;
            var leftMonitor = new WallpaperMonitor("left", 80, 40) { Bounds = new Rectangle(-80, 10, 80, 40) };
            var rightMonitor = new WallpaperMonitor("right", 80, 60) { Bounds = new Rectangle(0, 0, 80, 60) };
            Check(WallpaperComposer.VirtualBounds([leftMonitor, rightMonitor]) == new Rectangle(-80, 0, 160, 60), "Spanned image covers the bounding box of all monitors");
            // Wide red|blue image on the left monitor: Fill crops its centre, Fit letterboxes it.
            var wide = SolidImage("wide.png", 320, 40, Color.Red, Color.Blue);
            var tall = SolidImage("tall.png", 80, 60, Color.Lime, Color.Lime);
            var compositeStaging = new WallpaperStaging(stagingDirectory);
            var fillComposite = compositeStaging.ComposeAsync([new(leftMonitor, wide), new(rightMonitor, tall)], WallpaperFit.Fill, Color.Black).GetAwaiter().GetResult();
            using (var rendered = new Bitmap(fillComposite))
            {
                Check(rendered.Size == new Size(160, 60), "Composite matches the virtual desktop size");
                Check(Near(rendered.GetPixel(10, 30), Color.Red) && Near(rendered.GetPixel(70, 30), Color.Blue),
                    "Fill crops the centre of a wide image to the monitor");
                Check(Near(rendered.GetPixel(40, 3), Color.Black), "Areas outside every monitor use the background colour");
                Check(Near(rendered.GetPixel(120, 3), Color.Lime) && Near(rendered.GetPixel(120, 57), Color.Lime), "Second monitor fills its own bounds");
            }
            Check(compositeStaging.IsComposite(fillComposite) && compositeStaging.OriginalPath(fillComposite, "left") == wide
                && compositeStaging.OriginalPath(fillComposite, "RIGHT") == tall && compositeStaging.OriginalPath(fillComposite, "gone") == "",
                "Composite metadata records each monitor's original image");
            var crop = compositeStaging.CropFor(fillComposite, rightMonitor);
            Check(crop?.Area == new Rectangle(80, 0, 80, 60) && compositeStaging.CropFor(fillComposite, rightMonitor with { Bounds = new Rectangle(0, 0, 80, 61) }) == null,
                "Reuse a kept monitor's pixels only while its screen area is unchanged");
            var fitComposite = compositeStaging.ComposeAsync([new(leftMonitor, wide), new(rightMonitor, "", Crop: crop, Kept: true)],
                WallpaperFit.Fit, Color.FromArgb(255, 255, 0)).GetAwaiter().GetResult();
            using (var rendered = new Bitmap(fitComposite))
                Check(Near(rendered.GetPixel(40, 12), Color.FromArgb(255, 255, 0)) && Near(rendered.GetPixel(10, 30), Color.Red)
                    && Near(rendered.GetPixel(120, 30), Color.Lime), "Fit letterboxes with the background colour and copies kept pixels");
            var missingKept = compositeStaging.ComposeAsync([new(leftMonitor, wide), new(rightMonitor, Path.Combine(temporary, "missing-kept.png"), Kept: true)],
                WallpaperFit.Fill, Color.Black).GetAwaiter().GetResult();
            using (var rendered = new Bitmap(missingKept))
                Check(Near(rendered.GetPixel(120, 30), Color.Black), "An unreadable kept image shows the background instead of failing the rotation");
            var missingFailed = false;
            try { compositeStaging.ComposeAsync([new(leftMonitor, Path.Combine(temporary, "missing.png")), new(rightMonitor, tall)], WallpaperFit.Fill, Color.Black).GetAwaiter().GetResult(); }
            catch (IOException) { missingFailed = true; }
            Check(missingFailed && Directory.GetFiles(stagingDirectory).Length == 6, "A missing new image fails without leaving partial files");
            var seeThrough = Path.Combine(compositeFixtures, "see-through.png");
            using (var bitmap = new Bitmap(40, 20))
            {
                using (var graphics = Graphics.FromImage(bitmap)) { graphics.Clear(Color.Transparent); graphics.FillRectangle(Brushes.Red, 0, 0, 20, 20); }
                bitmap.Save(seeThrough, System.Drawing.Imaging.ImageFormat.Png);
            }
            var forWindows = compositeStaging.PrepareForWindowsAsync(seeThrough, Color.Blue).GetAwaiter().GetResult();
            using (var converted = new Bitmap(forWindows))
                Check(Path.GetExtension(forWindows) == ".jpg" && converted.Size == new Size(40, 20) && Near(converted.GetPixel(5, 10), Color.Red)
                    && Near(converted.GetPixel(35, 10), Color.Blue) && compositeStaging.OriginalPath(forWindows, "any") == seeThrough,
                    "A PNG becomes a full-size local JPEG for Windows, with transparency over the background colour");
            var localJpeg = Path.Combine(compositeFixtures, "photo.jpg");
            using (var bitmap = new Bitmap(8, 8)) bitmap.Save(localJpeg, System.Drawing.Imaging.ImageFormat.Jpeg);
            Check(compositeStaging.PrepareForWindowsAsync(localJpeg, Color.Black).GetAwaiter().GetResult() == localJpeg,
                "A local JPEG goes to Windows unchanged");
            compositeStaging.Discard(forWindows);
            var rgb = Path.Combine(compositeFixtures, "opaque.png");
            using (var bitmap = new Bitmap(101, 57, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.DarkOrange);
                    g.FillRectangle(Brushes.MidnightBlue, 0, 0, 101, 30);
                }
                bitmap.Save(rgb, System.Drawing.Imaging.ImageFormat.Png);
            }
            // GDI+ adds colour and resolution chunks. Make an untagged RGB fixture.
            var tagged = File.ReadAllBytes(rgb);
            using (var stream = new MemoryStream(tagged))
                Check(!PngHeader.IsPlainRgb(stream), "Colour-tagged PNGs keep the original rendering path");
            var dataOffset = 33;
            while (!tagged.AsSpan(dataOffset + 4, 4).SequenceEqual("IDAT"u8))
                dataOffset += 12 + System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(tagged.AsSpan(dataOffset));
            File.WriteAllBytes(rgb, [.. tagged[..33], .. tagged[dataOffset..]]);
            using (var stream = File.OpenRead(rgb))
                Check(PngHeader.IsPlainRgb(stream) && stream.Position == 0 && PngHeader.Dimensions(stream) == new Size(101, 57),
                    "Read an opaque PNG header without consuming the stream for conversion");
            using (var stream = File.OpenRead(seeThrough))
                Check(!PngHeader.IsPlainRgb(stream), "Transparency always goes through background compositing");
            var badHeader = File.ReadAllBytes(rgb);
            badHeader[18] ^= 1;
            using (var stream = new MemoryStream(badHeader))
                Check(PngHeader.Dimensions(stream) == null, "Reject damaged PNG header CRC");
            using (var stream = new MemoryStream(File.ReadAllBytes(rgb)[..^12]))
                Check(PngHeader.Dimensions(stream) == null, "Reject incomplete PNG without end marker");
            var opaqueJpeg = compositeStaging.PrepareForWindowsAsync(rgb, Color.White).GetAwaiter().GetResult();
            Check(File.ReadAllBytes(opaqueJpeg).AsSpan().IndexOf("Exif\0\0"u8) < 0,
                "The fast JPEG encoder writes pixels without EXIF metadata");
            using (var converted = new Bitmap(opaqueJpeg))
                Check(converted.Size == new Size(101, 57) && Near(converted.GetPixel(6, 8), Color.MidnightBlue)
                    && Near(converted.GetPixel(80, 48), Color.DarkOrange) && !converted.PropertyIdList.Contains(0x0112),
                    "Fast RGB conversion preserves odd-width bitmap stride, orientation and colours");
            compositeStaging.Discard(opaqueJpeg);
            var rgbMonitor = new WallpaperMonitor("rgb", 101, 57);
            var rgbSpan = compositeStaging.ComposeAsync([new(rgbMonitor, rgb)], WallpaperFit.Fit, Color.White).GetAwaiter().GetResult();
            using (var converted = new Bitmap(rgbSpan))
                Check(converted.Size == new Size(101, 57) && Near(converted.GetPixel(6, 8), Color.MidnightBlue)
                    && Near(converted.GetPixel(80, 48), Color.DarkOrange), "A 1:1 RGB composite preserves both rows and orientation");
            compositeStaging.Discard(rgbSpan);
            var beforeCancel = Directory.GetFiles(stagingDirectory).Length;
            var cancelled = new CancellationToken(true);
            foreach (var task in new[] { compositeStaging.PrepareForWindowsAsync(rgb, Color.Black, owner: cancelled),
                compositeStaging.ComposeAsync([new(leftMonitor, rgb)], WallpaperFit.Fit, Color.Black, owner: cancelled) })
            {
                try { task.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
                Check(task.IsCanceled && Directory.GetFiles(stagingDirectory).Length == beforeCancel && File.Exists(rgb),
                    "Cancelled preparation leaves no staged file or sidecar and preserves originals");
            }
            Check(!TrayApplication.CanApplyDirect(WallpaperFit.Fit, 0, 2)
                && !TrayApplication.CanApplyDirect(WallpaperFit.Span, 1, 2)
                && TrayApplication.CanApplyDirect(WallpaperFit.Span, 2, 2)
                && TrayApplication.CanApplyDirect(WallpaperFit.Fit, 1, 2),
                "Only change desktop position for a usable selection that preserves protected monitors");
            Check(TrayApplication.LeadTime(30, 0.3) == TimeSpan.FromSeconds(3)
                && TrayApplication.LeadTime(10, 25) == TimeSpan.FromSeconds(9)
                && TrayApplication.LeadTime(300, 30) == TimeSpan.FromSeconds(30),
                "Preparation lead adapts to slow reads and stays within the rotation interval");
            var fitFile = Path.Combine(temporary, "fit-preference");
            var fitPreference = new FitPreference(fitFile);
            Check(fitPreference.Resolve(WallpaperFit.Span) == WallpaperFit.Fill && fitPreference.Resolve(WallpaperFit.Fit) == WallpaperFit.Fit
                && new FitPreference(fitFile).Resolve(WallpaperFit.Span) == WallpaperFit.Fit, "Remember the Windows fit chosen before spanning");
            Directory.Delete(stagingDirectory, true);
            Directory.Delete(compositeFixtures, true);

            var accentKey = startupTestKey + @"\Accent";
            var accentRestore = Path.Combine(temporary, "accent-restore");
            var accent = new AccentColour(accentRestore, accentKey, accentKey) { UpdateTimeout = TimeSpan.FromMilliseconds(200) };
            int? AccentValue() { using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(accentKey); return key?.GetValue("AutoColorization") as int?; }
            void SetAccent(string name, int value) { using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(accentKey); key.SetValue(name, value, Microsoft.Win32.RegistryValueKind.DWord); }
            SetAccent("AutoColorization", 1);
            SetAccent("AccentColor", 0x123456);
            var now = DateTime.UtcNow;
            Check(!accent.BeforeChange(AccentColourMode.FollowWallpaper, now) && AccentValue() == 1 && !File.Exists(accentRestore),
                "Leave automatic accent colour alone while it follows every wallpaper");
            Check(!accent.BeforeChange(AccentColourMode.KeepFixed, now) && !accent.BeforeChange(AccentColourMode.KeepFixed, now)
                && AccentValue() == 0 && File.ReadAllLines(accentRestore)[0] == "1", "Fix the accent colour and remember the user's original choice once");
            accent.Release();
            Check(AccentValue() == 1 && !File.Exists(accentRestore), "Restore automatic accent colour when the option is turned off");
            accent.BeforeChange(AccentColourMode.KeepFixed, now);
            SetAccent("AutoColorization", 1);
            accent.Release();
            Check(AccentValue() == 1 && !File.Exists(accentRestore), "Keep a newer automatic choice made in Windows when the option is turned off");
            accent.BeforeChange(AccentColourMode.KeepFixed, now);
            SetAccent("AccentColor", 0x654321);
            Check(!accent.BeforeChange(AccentColourMode.KeepFixed, now) && AccentValue() == 0 && !File.Exists(accentRestore),
                "A colour picked in Windows while the accent is fixed stays and ends the app's management");
            SetAccent("AutoColorization", 1);
            Check(!accent.WillFollowEveryCall(AccentColourMode.UpdateHourly) && accent.WillFollowEveryCall(AccentColourMode.FollowWallpaper),
                "Automatic accent follows every wallpaper call only in the follow mode while Windows has it on");
            var updating = accent.BeforeChange(AccentColourMode.UpdateHourly, now);
            Check(updating && AccentValue() == 0, "The hourly update keeps automatic accent off until the last wallpaper call");
            accent.BeginUpdate();
            Check(AccentValue() == 1, "The first hourly change lets Windows pick a new accent");
            SetAccent("AccentColor", 0x0000ff); // Windows picks the new accent.
            accent.AfterChangeAsync(true, now).GetAwaiter().GetResult();
            Check(AccentValue() == 0 && File.ReadAllLines(accentRestore) is ["1", var recorded] && recorded == 0x0000ff.ToString(),
                "After the update the accent is fixed again and the new colour is recorded");
            Check(!accent.BeforeChange(AccentColourMode.UpdateHourly, now.AddMinutes(59)) && AccentValue() == 0, "Changes within the hour keep the accent fixed");
            Check(accent.BeforeChange(AccentColourMode.UpdateHourly, now.AddMinutes(61)), "The accent updates again after an hour");
            accent.BeginUpdate();
            accent.AfterChangeAsync(false, now.AddMinutes(61)).GetAwaiter().GetResult();
            Check(AccentValue() == 0 && accent.BeforeChange(AccentColourMode.UpdateHourly, now.AddMinutes(62)),
                "A failed wallpaper change fixes the accent again and retries the update next time");
            accent.AfterChangeAsync(true, now.AddMinutes(62)).GetAwaiter().GetResult();
            accent.Release();
            Check(AccentValue() == 1 && !File.Exists(accentRestore), "Following every wallpaper again restores automatic accent colour");
            using (var screen = new ScreenVisibility())
            {
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while (!screen.DisplayStateKnown && waited.ElapsedMilliseconds < 2000) { Application.DoEvents(); Thread.Sleep(10); }
                Check(screen.DisplayStateKnown, "Windows reports the display power state to the tray app");
                Check(ScreenVisibility.SessionState().Active, "The interactive session reads as connected");
            }
            Check(!InputIdle.HasBeenIdle(30_999, 1_000), "Recent input defers automatic wallpaper changes");
            Check(InputIdle.HasBeenIdle(31_000, 1_000), "Automatic changes can run after 30 seconds of inactivity");
            Check(InputIdle.HasBeenIdle(25_000, unchecked((uint)-5_000)), "Input idle detection handles Windows tick count wraparound");
            Check(!InputIdle.HasBeenIdle(10_000, 10_001), "A slightly future input timestamp does not trigger rotation");
            Check(!InputIdle.HasBeenIdle(90_999, 1_000, 90) && InputIdle.HasBeenIdle(91_000, 1_000, 90), "A custom no-input wait is honoured");
            var leftScreen = new Rectangle(-1920, 0, 1920, 1080);
            var rightScreen = new Rectangle(0, 0, 2560, 1440);
            Check(FullscreenWindows.Covers(leftScreen, leftScreen), "Detect exact fullscreen coverage on a negative-coordinate monitor");
            Check(!FullscreenWindows.Covers(leftScreen, rightScreen), "Fullscreen coverage does not pause a different monitor");
            Check(!FullscreenWindows.Covers(new Rectangle(0, 0, 2560, 1400), rightScreen), "A maximised window leaving room for the taskbar does not count as fullscreen");
            Check(FullscreenWindows.Covers(Rectangle.FromLTRB(-1920, 0, 2560, 1440), leftScreen)
                && FullscreenWindows.Covers(Rectangle.FromLTRB(-1920, 0, 2560, 1440), rightScreen), "A spanning fullscreen window protects every covered monitor");
            var startupCommand = LoginStartup.BuildCommand(@"C:\Apps With Spaces\WallpaperChanger.exe", null);
            Check(startupCommand == "\"C:\\Apps With Spaces\\WallpaperChanger.exe\" --startup", "Quote executable paths for login startup");
            Check(LoginStartup.BuildCommand(@"C:\Program Files\dotnet\dotnet.exe", @"C:\My App\WallpaperChanger.dll")
                == "\"C:\\Program Files\\dotnet\\dotnet.exe\" \"C:\\My App\\WallpaperChanger.dll\" --startup", "Support login startup when launched through dotnet");
            var loginStartup = new LoginStartup(startupTestKey, startupCommand);
            Check(!loginStartup.IsEnabled, "Login startup is off without an entry");
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(startupTestKey)) key.SetValue("OtherApp", "untouched");
            loginStartup.SetEnabled(true);
            loginStartup.SetEnabled(true);
            Check(loginStartup.IsEnabled, "Enable login startup idempotently");
            loginStartup.SetEnabled(false);
            loginStartup.SetEnabled(false);
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(startupTestKey))
                Check(!loginStartup.IsEnabled && (string?)key?.GetValue("OtherApp") == "untouched", "Disable only our startup entry and preserve other applications");
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(startupTestKey, writable: true)) key!.SetValue(LoginStartup.ValueName, "old application path");
            Check(!loginStartup.IsEnabled, "A stale startup path does not count as enabled for this executable");
            loginStartup.SetEnabled(true);
            Check(loginStartup.IsEnabled, "Enabling startup updates a stale application path");
            loginStartup.SetEnabled(false);
            File.WriteAllText(Path.Combine(temporary, "photo.JPG"), "scanner fixture");
            File.WriteAllText(Path.Combine(temporary, "ignore.txt"), "not an image");
            Directory.CreateDirectory(Path.Combine(temporary, "nested"));
            File.WriteAllText(Path.Combine(temporary, "nested", "other.png"), "scanner fixture");
            Check(FolderScanner.Scan(temporary, false).Images.Length == 1, "Scan supported extensions without recursion");
            Check(FolderScanner.Scan(temporary, true).Images.Length == 2, "Scan subfolders");
            Check(!FolderScanner.Scan(Path.Combine(temporary, "missing"), true).Available, "Detect missing location");
            Check(FolderScanner.Scan(temporary, true).Available, "Detect recovered location");
            var missingFolder = Path.Combine(temporary, "missing");
            var missingResult = FolderScanner.Scan(missingFolder, false);
            Check(missingResult.Diagnostics.Contains(missingFolder) && missingResult.Diagnostics.Contains("List files")
                && missingResult.Diagnostics.Contains("0x80070003") && missingResult.Diagnostics.Contains("Windows error 3"), "Missing folder diagnostics include exact path, operation and Windows error");
            var pendingProgress = new FolderScanProgress(temporary, true);
            pendingProgress.Operation("List files", temporary);
            var unconfirmed = pendingProgress.Snapshot(true);
            Check(unconfirmed.IsScanning && !unconfirmed.Available && !unconfirmed.HasWarnings
                && unconfirmed.Diagnostics.Contains("availability not yet confirmed"), "Pending access is scanning rather than a confirmed folder failure");
            pendingProgress.FolderRead(temporary);
            pendingProgress.ImageChecked(Path.Combine(temporary, "photo.JPG"), null);
            pendingProgress.Operation("Read image dimensions", Path.Combine(temporary, "slow.jpg"));
            var slowResult = pendingProgress.Snapshot(true);
            Check(slowResult.IsScanning && slowResult.Available && slowResult.Images.Length == 1
                && slowResult.Diagnostics.Contains("slow.jpg") && slowResult.Diagnostics.Contains("Read image dimensions"), "Slow scan retains images and reports current operation without marking root unavailable");
            pendingProgress.Error(Path.Combine(temporary, "restricted"), "List files", new UnauthorizedAccessException("Access denied"));
            var partialResult = pendingProgress.Snapshot(false);
            Check(partialResult.Available && partialResult.HasWarnings && partialResult.Images.Length == 1
                && partialResult.Diagnostics.Contains("restricted") && partialResult.Diagnostics.Contains("Access denied"), "Subfolder access errors preserve accessible root and available images");

            var sizes = Path.Combine(temporary, "sizes");
            Directory.CreateDirectory(Path.Combine(sizes, "nested"));
            void ImageFixture(string relativePath, int width, int height)
            {
                using var bitmap = new Bitmap(width, height);
                bitmap.Save(Path.Combine(sizes, relativePath), System.Drawing.Imaging.ImageFormat.Png);
            }
            ImageFixture("exact.png", 100, 80);
            ImageFixture("narrow.png", 99, 100);
            ImageFixture("short.png", 120, 79);
            ImageFixture(Path.Combine("nested", "large.png"), 120, 100);
            File.WriteAllText(Path.Combine(sizes, "broken.jpg"), "invalid image");
            var smallMonitor = new WallpaperMonitor("small", 200, 160);
            WallpaperMonitor[] filterMonitors = [smallMonitor];
            var filtered = FolderScanner.Scan(sizes, true, filterMonitors, 50, 50);
            Check(filtered.Images.Select(Path.GetFileName).Order().SequenceEqual(new[] { "exact.png", "large.png" }), "Include exact threshold and larger images; reject either smaller dimension");
            Check(filtered.Available && filtered.Detail.Contains("2 below minimum size") && filtered.Detail.Contains("1 unreadable"), "Report size exclusions and corrupt images without marking folder unavailable");
            Check(filtered.Diagnostics.Contains("broken.jpg") && filtered.Diagnostics.Contains("Read image dimensions"), "Unreadable image diagnostics identify the affected file");
            Check(FolderScanner.Scan(sizes, false, filterMonitors, 50, 50).Images.Length == 1, "Apply size filter without scanning subfolders");
            Check(FolderScanner.Scan(sizes, true, filterMonitors, 50, 0).Images.Length == 3, "Allow width-only threshold");
            Check(FolderScanner.Scan(sizes, true, filterMonitors, 0, 50).Images.Length == 3, "Allow height-only threshold");
            Check(FolderScanner.Scan(sizes, true).Images.Length == 5, "Zero thresholds disable dimension filtering");
            Check(FolderScanner.Scan(sizes, true, filterMonitors, 100, 100).Images.Length == 0, "Handle no images meeting thresholds");
            Check(Directory.GetFiles(sizes, "*", SearchOption.AllDirectories).Length == 5, "Filtering preserves every original file");
            using (File.Open(Path.Combine(sizes, "exact.png"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check(true, "Dimension checks release image file handles");
            var roundTrip = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(new Settings { MinimumWidthPercent = 100, MinimumHeightPercent = 80 }))!;
            Check(roundTrip.MinimumWidthPercent == 100 && roundTrip.MinimumHeightPercent == 80, "Persist both dimension thresholds");
            var legacy = System.Text.Json.JsonSerializer.Deserialize<Settings>("{}")!;
            Check(legacy.MinimumWidthPercent == 0 && legacy.MinimumHeightPercent == 0, "Existing settings default to no size filter");
            Check(legacy.TraySingleClick == TrayClickAction.ChangeWallpapers && legacy.TrayDoubleClick == TrayClickAction.OpenSettings,
                "Existing settings use the new tray click defaults");
            Check(!legacy.MinimizeToTray, "Existing settings keep normal taskbar minimization");
            var asyncResult = Task.Run(async () => await new FolderScanner().ScanAsync(new Settings { Folders = [sizes], MinimumWidthPercent = 50, MinimumHeightPercent = 50 }, filterMonitors)).GetAwaiter().GetResult();
            Check(asyncResult.Single().Images.Length == 2, "Background scans apply configured size thresholds");

            var catalogPath = Path.Combine(temporary, "test-images.db");
            var catalog = new ImageCatalog(catalogPath);
            var thumbRoot = Directory.CreateDirectory(Path.Combine(temporary, "thumbnail-policy")).FullName;
            var thumbDir = Directory.CreateDirectory(Path.Combine(thumbRoot, ".imageviewer-thumbnails")).FullName;
            var thumbPath = Path.Combine(thumbDir, "preview.png");
            File.Copy(Path.Combine(sizes, "exact.png"), thumbPath);
            Check(FolderScanner.Scan(thumbRoot, true, catalog: catalog, skipThumbnailFolders: false).Images.Single() == thumbPath
                && FolderScanner.Scan(thumbRoot, true, catalog: catalog).Images.Length == 0
                && catalog.Load(thumbRoot)[thumbPath].ArchivedAt == null
                && FolderScanner.Scan(thumbDir, true).Images.Single() == thumbPath,
                "Skipping generated thumbnails respects explicit roots and leaves excluded catalog entries intact");
            var recheck = new FolderScanner(work => Task.FromResult(work()), catalog);
            var checkFolder = new Settings { Folders = [thumbDir] };
            FolderResult ValidateFolder() => recheck.ScanAsync(checkFolder, filterMonitors, false).GetAwaiter().GetResult().Single();
            Check(ValidateFolder().Images.Length == 1, "Valid thumbnail root can be explicitly selected");
            var originalPng = File.ReadAllBytes(thumbPath);
            File.WriteAllBytes(thumbPath, [.. originalPng[..33], .. new byte[24], .. originalPng[^12..]]);
            recheck.ReportDecodeFailure(thumbPath);
            recheck.RequestRefresh();
            var rejected = ValidateFolder();
            Check(rejected.Images.Length == 0 && rejected.Diagnostics.Contains(thumbPath) && recheck.FailedDecodes.Contains(thumbPath),
                "A decode failure forces full validation even with intact PNG header and end marker");
            File.WriteAllBytes(thumbPath, originalPng);
            recheck.RequestRefresh();
            Check(ValidateFolder().Images.Length == 1 && !recheck.FailedDecodes.Contains(thumbPath),
                "Repaired images return to rotation after successful validation");
            var cachedProgress = new FolderScanProgress(thumbRoot, true);
            cachedProgress.ImageChecked(thumbPath, new Size(100, 80));
            var originalSnapshot = cachedProgress.Snapshot(true);
            var repeatedSnapshot = cachedProgress.Snapshot(true);
            cachedProgress.ImageChecked("more", new Size(1, 1));
            Check(originalSnapshot.Images == repeatedSnapshot.Images && originalSnapshot.ImageSizes == repeatedSnapshot.ImageSizes
                && cachedProgress.Snapshot(true).Images.Length == 2 && originalSnapshot.Images.Length == 1,
                "Unchanged progress shares immutable candidates and new images invalidate them");
            FolderScanner.Scan(sizes, true, catalog: catalog);
            var reopened = new ImageCatalog(catalogPath);
            var exactPath = Path.Combine(sizes, "exact.png");
            var nestedPath = Path.Combine(sizes, "nested", "large.png");
            Check(reopened.Load(sizes).Count == 5 && reopened.Load(sizes)[exactPath].Dimensions == new Size(100, 80),
                "SQLite persists dimensions for all images even with size filtering disabled");
            FolderScanner.Scan(sizes, false, catalog: reopened);
            Check(reopened.Load(sizes)[nestedPath].ArchivedAt == null, "A nonrecursive scan leaves nested catalog entries active");
            var isolated = Path.Combine(temporary, "isolated");
            Directory.CreateDirectory(isolated);
            var missingImage = Path.Combine(isolated, "missing.png");
            File.Copy(exactPath, missingImage);
            FolderScanner.Scan(isolated, true, catalog: catalog);
            Directory.Move(isolated, isolated + "-offline");
            FolderScanner.Scan(isolated, true, catalog: catalog);
            Check(reopened.Load(isolated)[missingImage].ArchivedAt == null, "An unavailable location does not archive its images");
            Directory.Move(isolated + "-offline", isolated);
            File.Delete(missingImage);
            var emptyScan = FolderScanner.Scan(isolated, true, catalog: catalog);
            var archivedAt = reopened.Load(isolated)[missingImage].ArchivedAt;
            Check(emptyScan.Images.Length == 0 && archivedAt.HasValue && reopened.Load(sizes)[exactPath].ArchivedAt == null,
                "Missing images are archived and excluded from rotation without affecting other locations");
            FolderScanner.Scan(isolated, true, catalog: catalog);
            Check(reopened.Load(isolated)[missingImage].ArchivedAt == archivedAt, "Rescanning a missing image preserves its archive date");
            File.Copy(nestedPath, missingImage);
            var restored = FolderScanner.Scan(isolated, true, [smallMonitor], 50, 50, catalog: reopened);
            Check(restored.Images.Single() == missingImage && reopened.Load(isolated)[missingImage] is { ArchivedAt: null, Dimensions: { Width: 120, Height: 100 } },
                "Returning files are reactivated and changed files refresh stored dimensions");
            File.Delete(missingImage);
            FolderScanner.Scan(isolated, true, catalog: reopened);
            var archived = DateTimeOffset.FromUnixTimeMilliseconds(reopened.Load(isolated)[missingImage].ArchivedAt!.Value);
            reopened.DeleteExpired(archived.AddDays(7).AddMilliseconds(-1), 7);
            Check(reopened.Load(isolated).ContainsKey(missingImage), "Archived images are kept for the full retention period");
            reopened.DeleteExpired(archived.AddDays(7), 8);
            Check(reopened.Load(isolated).ContainsKey(missingImage), "Extending retention also extends existing archives");
            reopened.DeleteExpired(archived.AddDays(7), 7);
            Check(reopened.Load(isolated).Count == 0 && reopened.Load(sizes).ContainsKey(exactPath),
                "Expired archive records are deleted while active records remain");

            // Hold completion independently of scan progress to simulate a stalled
            // network scan without relying on network access or timing sleeps.
            var completion = new TaskCompletionSource<FolderResult>();
            Func<FolderResult>? scanWork = null;
            var starts = 0;
            var pollingScanner = new FolderScanner(work => { starts++; scanWork = work; return completion.Task; });
            var pollingSettings = new Settings { Folders = [sizes], MinimumWidthPercent = 50, MinimumHeightPercent = 50 };
            var initialPoll = pollingScanner.ScanAsync(pollingSettings, filterMonitors, waitForProgress: false);
            Check(initialPoll.IsCompletedSuccessfully && initialPoll.Result.Single().IsScanning,
                "Tray scan polling returns immediately while a scan is outstanding");
            var completedScan = scanWork!();
            var progressPoll = pollingScanner.ScanAsync(pollingSettings, filterMonitors, waitForProgress: false);
            var candidates = progressPoll.Result.Single();
            Check(progressPoll.IsCompletedSuccessfully && candidates.IsScanning && candidates.Images.Length == 2 && starts == 1,
                "Polling publishes usable images before scan completion without starting another scan");
            Check(WallpaperSelection.ChooseForMonitors(candidates.Images, candidates.ImageSizes, [smallMonitor, new WallpaperMonitor("large", 240, 200)],
                50, 50, new Dictionary<string, string>()).Count == 2,
                "Unfinished scan candidates can supply distinct wallpapers for every monitor");
            var changedFilter = new Settings { Folders = [sizes], MinimumWidthPercent = 100, MinimumHeightPercent = 100 };
            var stalePoll = pollingScanner.ScanAsync(changedFilter, filterMonitors, waitForProgress: false).Result.Single();
            Check(stalePoll.IsScanning && stalePoll.Images.Length == 0 && starts == 1,
                "Polling excludes old filter candidates while retaining the outstanding scan");
            completion.SetResult(completedScan);
            var finalPoll = pollingScanner.ScanAsync(pollingSettings, filterMonitors, waitForProgress: false).Result.Single();
            Check(!finalPoll.IsScanning && finalPoll.Images.Length == 2,
                "Polling collects the final scan result when the worker finishes");

            var clock = new ScanTestClock();
            var scanJobs = new List<TaskCompletionSource<FolderResult>>();
            var multiFolderScanner = new FolderScanner(_ =>
            {
                var scan = new TaskCompletionSource<FolderResult>();
                scanJobs.Add(scan);
                return scan.Task;
            }, clock: clock, refreshInterval: TimeSpan.FromSeconds(30));
            var multiFolderSettings = new Settings { Folders = [sizes, isolated], MinimumWidthPercent = 50, MinimumHeightPercent = 50 };
            FolderResult[] PollFolders() => multiFolderScanner.ScanAsync(multiFolderSettings, filterMonitors, waitForProgress: false).GetAwaiter().GetResult();

            var starting = PollFolders();
            Check(multiFolderScanner.NextPollUtc(starting) == clock.Now.UtcDateTime.AddSeconds(5)
                && multiFolderScanner.NextPollUtc([]) == DateTime.MaxValue, "Only active scans need short progress polls");
            Check(starting.All(folder => folder.IsScanning && folder.Detail == "Scanning…") && scanJobs.Count == 2,
                "New folder scans show progress before reporting an image count");
            scanJobs[0].SetResult(completedScan);
            var staggered = PollFolders();
            Check(!staggered[0].IsScanning && staggered[0].Images.Length == 2 && staggered[1].IsScanning,
                "A fast folder publishes its result while the other folder keeps scanning");
            clock.Now = clock.Now.AddSeconds(25);
            var beforeRefresh = PollFolders();
            Check(beforeRefresh[0] == staggered[0] && beforeRefresh[1].IsScanning && scanJobs.Count == 2,
                "Polling a slow folder does not restart a completed folder before its refresh is due");
            clock.Now = clock.Now.AddSeconds(5);
            var refreshing = PollFolders();
            Check(refreshing[0].IsScanning && refreshing[0].Detail == "Refreshing (2 images at last scan)"
                && refreshing[1].IsScanning && scanJobs.Count == 3,
                "A due refresh keeps the last folder count visible and reuses the other folder's scan");
            Check(WallpaperSelection.ChooseForMonitors(refreshing.SelectMany(folder => folder.Images).ToArray(),
                refreshing[0].ImageSizes, [smallMonitor, new WallpaperMonitor("large", 240, 200)],
                50, 50, new Dictionary<string, string>()).Count == 2,
                "Rotation can assign wallpapers from the last completed scan before either refresh worker reports progress");
            var stricterSettings = new Settings { Folders = [sizes, isolated], MinimumWidthPercent = 100, MinimumHeightPercent = 100 };
            var newFilter = multiFolderScanner.ScanAsync(stricterSettings, filterMonitors, waitForProgress: false).Result;
            Check(newFilter.All(folder => folder.IsScanning && folder.Images.Length == 0) && scanJobs.Count == 3,
                "A changed filter excludes retained candidates without starting duplicate scans");
            scanJobs[1].SetResult(emptyScan);
            scanJobs[2].SetResult(new FolderResult(sizes, true, [], "0 images"));
            var finished = PollFolders();
            Check(multiFolderScanner.NextPollUtc(finished) == clock.Now.UtcDateTime.AddSeconds(30),
                "Completed folders sleep until the next refresh deadline");
            Check(!finished[0].IsScanning && finished[0].Detail == "0 images" && finished[1] == emptyScan,
                "A completed refresh can replace the last count with a confirmed zero");

            var uhd = new WallpaperMonitor("4k", 3840, 2160);
            Check(WallpaperSelection.MeetsMinimum(new Size(1920, 1080), uhd, 50, 50), "50 percent of 4K accepts 1920 x 1080");
            Check(!WallpaperSelection.MeetsMinimum(new Size(1919, 1080), uhd, 50, 50), "Reject width one pixel below percentage threshold");
            Check(!WallpaperSelection.MeetsMinimum(new Size(1920, 1079), uhd, 50, 50), "Reject height one pixel below percentage threshold");
            Check(!WallpaperSelection.MeetsMinimum(new Size(50, 50), new WallpaperMonitor("odd", 101, 101), 50, 50), "Round fractional pixel requirements up");
            Check(!WallpaperSelection.MeetsMinimum(new Size(1280, 720), uhd, 100, 100), "Smaller images are not enlarged to fit before checking");
            Check(WallpaperSelection.MeetsMinimum(new Size(7680, 4320), uhd, 100, 100), "A larger image with the screen's shape fills it after shrinking");
            Check(WallpaperSelection.MeetsMinimum(new Size(6000, 4000), uhd, 84, 100) && !WallpaperSelection.MeetsMinimum(new Size(6000, 4000), uhd, 85, 100),
                "A larger 3:2 photo shrunk to fit 16:9 covers 84 percent of the width");
            Check(WallpaperSelection.MeetsMinimum(new Size(7680, 1080), uhd, 100, 25) && !WallpaperSelection.MeetsMinimum(new Size(7680, 1080), uhd, 100, 26),
                "A panorama wider than the screen is measured after shrinking, not at its original height");
            Check(!WallpaperSelection.MeetsMinimum(new Size(0, 0), uhd, 10, 10) && WallpaperSelection.MeetsMinimum(new Size(0, 0), uhd, 0, 0),
                "Reject empty dimensions only when a threshold is set");
            var largeMonitor = new WallpaperMonitor("large", 240, 200);
            var mixed = FolderScanner.Scan(sizes, true, [smallMonitor, largeMonitor], 50, 50);
            Check(mixed.Images.Length == 2, "Retain images qualifying for at least one monitor");
            var assignment = WallpaperSelection.ChooseForMonitors(mixed.Images, mixed.ImageSizes, [smallMonitor, largeMonitor], 50, 50, new Dictionary<string, string>());
            Check(assignment.Count == 2 && Path.GetFileName(assignment[0]) == "exact.png" && Path.GetFileName(assignment[1]) == "large.png", "Assign smaller image to small monitor and reserve larger image for large monitor");
            Check(WallpaperSelection.ChooseForMonitors(filtered.Images, filtered.ImageSizes, [largeMonitor, largeMonitor with { Id = "another" }], 50, 50, new Dictionary<string, string>()).Count == 0, "Keep existing wallpapers if no unique qualifying assignment exists");
            Check(WallpaperSelection.ChooseForMonitors(["one", "two"], new Dictionary<string, Size>(), [smallMonitor, largeMonitor], 0, 0, new Dictionary<string, string>()).Distinct().Count() == 2, "Disabled percentages retain unique selection without dimensions");

            var pool = new WallpaperPool([mixed, mixed with { Images = mixed.Images.Select(path => path.ToUpperInvariant()).ToArray() }]);
            var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var old = new Dictionary<string, string> { [largeMonitor.Id] = assignment[1] };
            Check(pool.CountAvailable(excluded) == 2 && pool.Choose([smallMonitor, largeMonitor], 50, 50, old, excluded).SequenceEqual(assignment),
                "Indexed selection deduplicates paths and falls back to an exact assignment when a repeat is required");
            excluded.Add(assignment[1].ToUpperInvariant());
            Check(pool.CountAvailable(excluded) == 1 && pool.Choose([smallMonitor, largeMonitor], 50, 50, old, excluded).Count == 0,
                "Indexed selection excludes reserved and deleted paths regardless of casing");

            var monitors = new[] { new WallpaperMonitor("one", 1920, 1080), new WallpaperMonitor("two", 3840, 2160), new WallpaperMonitor("three", 1080, 1920) };
            var previous = new Dictionary<string, string> { ["one"] = "a.jpg", ["two"] = "b.jpg", ["three"] = "c.jpg" };
            for (var i = 0; i < 100; i++)
            {
                var chosen = WallpaperSelection.ChooseForMonitors(["a.jpg", "b.jpg", "c.jpg", "d.jpg", "A.JPG"], new Dictionary<string, Size>(), monitors, 0, 0, previous);
                Check(chosen.Count == 3 && chosen.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 3, "Unique per-monitor selection " + i);
            }
            Check(WallpaperSelection.ChooseForMonitors([], new Dictionary<string, Size>(), monitors, 0, 0, previous).Count == 0, "Handle empty collection");
            Check(WallpaperSelection.ChooseForMonitors(["a.jpg"], new Dictionary<string, Size>(), monitors, 0, 0, previous).Count == 0, "Never duplicate insufficient images");
            Check(WallpaperSelection.ChooseForMonitors(["a.jpg", "b.jpg"], new Dictionary<string, Size>(), [monitors[0]], 0, 0, previous).Single() == "b.jpg", "Prefer a different image when alternatives are available");
            using var desktop = new DesktopWallpaper();
            var connected = desktop.Monitors();
            Check(connected.Count > 0, $"Enumerate active monitors using Windows COM ({connected.Count})");
            Check(connected.All(monitor => monitor.Width > 0 && monitor.Height > 0), "Read active monitor pixel dimensions");
            Check(connected.All(monitor => monitor.Bounds.Size == new Size(monitor.Width, monitor.Height)), "Monitor bounds retain desktop positions and pixel dimensions");
            Check(!DisplayTopology.Matches(connected.Select(monitor => monitor with { Id = "unrecognized" }).ToArray()),
                "Fast display check rejects unrecognized monitor identities");
            Check(!DisplayTopology.Matches(connected.Select(monitor => monitor with { Bounds = Rectangle.Empty }).ToArray()),
                "Fast display check rejects stale monitor positions");
            using (var fullscreen = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = connected[0].Bounds, ShowInTaskbar = false })
            {
                fullscreen.Show();
                Application.DoEvents();
                Check(FullscreenWindows.TryGetAppBounds(fullscreen.Handle, out var fullscreenBounds)
                    && FullscreenWindows.Covers(fullscreenBounds, connected[0].Bounds), "A regular borderless fullscreen app is still protected");
                Check(FullscreenWindows.CoveredMonitors(connected).Contains(connected[0].Id), "Detect a real borderless fullscreen window through Windows enumeration");
                fullscreen.Hide();
                Check(!FullscreenWindows.TryGetAppBounds(fullscreen.Handle, out _), "Hidden fullscreen windows do not pause rotation");
            }
            using (var overlay = new ClickThroughTestOverlay { Bounds = connected.Select(monitor => monitor.Bounds).Aggregate(Rectangle.Union) })
            {
                overlay.Show();
                Application.DoEvents();
                Check(!FullscreenWindows.TryGetAppBounds(overlay.Handle, out _), "A click-through overlay spanning both monitors does not pause either monitor");
                overlay.Hide();
            }
            using var normal = TrayIcons.Create(false);
            using var warning = TrayIcons.Create(true);
            Check(normal.Handle != IntPtr.Zero && warning.Handle != IntPtr.Zero, "Create both tray icons");
            Settings? saved = null;
            using var form = new SettingsForm(new Settings { Folders = [temporary, @"\\server\photos"], LockScreenFolders = [@"\\server\lock"], MinimumWidthPercent = 100, MinimumHeightPercent = 80 }, updated => saved = updated, () => { }, normal, loginStartup);
            form.UpdateStatus("2 monitors • 120 images • Every 300 seconds", [FolderScanner.Scan(temporary, true)]);
            form.ShowInForeground();
            Application.DoEvents();
            MinimizeWindow(form);
            Check(form.Visible && form.WindowState == FormWindowState.Minimized, "Minimize to the taskbar by default");
            form.ShowInForeground();
            Check(form.Visible && form.WindowState == FormWindowState.Normal, "Restore settings window when opened from tray");
            form.Hide();
            form.ShowInForeground();
            Check(form.Visible, "Reopen hidden settings window from tray");
            var tabs = form.Controls[0].Controls.OfType<TabControl>().Single();
            Check(tabs.TabPages.Cast<TabPage>().Select(page => page.Text).SequenceEqual(new[] { "File locations", "Lock screen", "Image size", "Rotation", "System tray", "Accent colour" }),
                "Show six settings pages with file locations then lock screen first");
            var waitForIdleBox = (CheckBox)form.Controls.Find(nameof(Settings.WaitForIdleInput), true).Single();
            var skipThumbnails = (CheckBox)form.Controls.Find(nameof(Settings.SkipThumbnailFolders), true).Single();
            Check(skipThumbnails.Checked, "Skip generated thumbnail folders by default");
            skipThumbnails.Checked = false;
            Check(waitForIdleBox.Checked && waitForIdleBox.Parent?.Parent?.Parent == tabs.TabPages[3], "Waiting for no input is on by default and lives on the Rotation page");
            Check(form.Controls.Find("IntervalSeconds", true).Single().Parent?.Parent?.Parent == tabs.TabPages[3], "The change interval is on the Rotation page");
            var idleSecondsInput = (NumericUpDown)form.Controls.Find(nameof(Settings.IdleSeconds), true).Single();
            Check(idleSecondsInput.Value == 30 && idleSecondsInput.Enabled, "The no-input wait defaults to 30 seconds and can be edited");
            idleSecondsInput.Value = 90;
            waitForIdleBox.Checked = false;
            Check(!idleSecondsInput.Enabled, "The no-input seconds box is greyed out while the wait is off");
            tabs.SelectedIndex = 4;
            var startupButton = (Button)form.Controls.Find("RunAtLogin", true).Single();
            Check(startupButton.Text == "Run at login: Off", "Show disabled login startup state");
            startupButton.PerformClick();
            Check(loginStartup.IsEnabled && startupButton.Text == "Run at login: On", "Login button enables startup immediately");
            startupButton.PerformClick();
            Check(!loginStartup.IsEnabled && startupButton.Text == "Run at login: Off", "Login button disables startup immediately");
            Check(((NumericUpDown)form.Controls.Find("MinimumWidthPercent", true).Single()).Value == 100
                && ((NumericUpDown)form.Controls.Find("MinimumHeightPercent", true).Single()).Value == 80, "Display configured size thresholds");
            ((NumericUpDown)form.Controls.Find("MinimumWidthPercent", true).Single()).Value = 50;
            ((NumericUpDown)form.Controls.Find("MinimumHeightPercent", true).Single()).Value = 75;
            var retentionInput = (NumericUpDown)form.Controls.Find("MissingImageRetentionDays", true).Single();
            Check(retentionInput.Value == 7, "Show the default seven-day archive period");
            retentionInput.Value = 14;
            var singleClick = (ComboBox)form.Controls.Find(nameof(Settings.TraySingleClick), true).Single();
            var doubleClick = (ComboBox)form.Controls.Find(nameof(Settings.TrayDoubleClick), true).Single();
            var minimizeToTray = (CheckBox)form.Controls.Find(nameof(Settings.MinimizeToTray), true).Single();
            Check(!minimizeToTray.Checked, "Minimize to system tray is unchecked by default");
            Check(singleClick.Text == "Change wallpapers" && doubleClick.Text == "Open settings", "Display the default tray click actions");
            singleClick.SelectedItem = singleClick.Items.Cast<object>().Single(item => item.ToString() == "Open settings");
            doubleClick.SelectedItem = doubleClick.Items.Cast<object>().Single(item => item.ToString() == "Do nothing");
            var saveButton = (Button)form.Controls.Find("SaveSettings", true).Single();
            var folderRows = form.Controls.Find("FolderList", true).OfType<ListView>().Single();
            Check(folderRows.CheckBoxes && folderRows.Items.Cast<ListViewItem>().All(item => item.Checked), "Folders are ticked (in use) by default");
            (string Path, bool Enabled)? toggled = null;
            form.FolderEnabledChanged = (path, enabled) => toggled = (path, enabled);
            folderRows.Items[1].Checked = false;
            form.FolderEnabledChanged = null;
            Check(folderRows.Items[1].SubItems[1].Text.StartsWith("Off"), "Unticking a folder marks it as not used");
            Check(toggled == (@"\\server\photos", false), "Unticking a folder applies it without waiting for Save settings");
            var lockRows = form.Controls.Find("LockScreenFolderList", true).OfType<ListView>().Single();
            Check(lockRows != folderRows && lockRows.Items.Count == 1 && lockRows.Items[0].Text == @"\\server\lock", "Show the lock screen folders in their own list");
            Check(lockRows.Parent?.Parent?.Parent == tabs.TabPages[1], "The lock screen folders are on the Lock screen page");
            tabs.SelectedIndex = 1;
            Application.DoEvents();
            (string Path, bool Enabled)? lockToggled = null;
            form.LockScreenFolderEnabledChanged = (path, enabled) => lockToggled = (path, enabled);
            lockRows.Items[0].Checked = false;
            form.LockScreenFolderEnabledChanged = null;
            tabs.SelectedIndex = 4;
            Check(lockToggled == (@"\\server\lock", false) && toggled == (@"\\server\photos", false), "Unticking a lock screen folder applies it on its own");
            form.UpdateLockScreenStatus("Lock screen: lake.jpg", [new FolderResult(@"\\server\lock", true, [], "12 images")]);
            Check(form.Controls.Find("LockScreenStatus", true).Single().Text == "Lock screen: lake.jpg", "Show the lock screen status");
            minimizeToTray.Checked = true;
            MinimizeWindow(form);
            Check(form.Visible && form.WindowState == FormWindowState.Minimized, "Unsaved minimize changes leave taskbar behavior in effect");
            form.ShowInForeground();
            saveButton.PerformClick();
            Check(saved?.MinimumWidthPercent == 50 && saved.MinimumHeightPercent == 75, "Save edited width and height percentages from settings window");
            Check(saved?.MissingImageRetentionDays == 14, "Save the edited archive period from the settings window");
            Check(saved?.SkipThumbnailFolders == false, "Save the option to scan thumbnail folders");
            Check(saved?.WaitForIdleInput == false, "Save turning off the wait for no input");
            Check(saved?.IdleSeconds == 90, "Save the edited no-input wait in seconds");
            Check(saved?.Folders.Count == 2 && saved.DisabledFolders.SequenceEqual([@"\\server\photos"]) && saved.EnabledFolders.SequenceEqual([temporary]),
                "Save unticked folders as disabled and keep them out of the scanned folders");
            Check(saved?.LockScreenFolders.SequenceEqual([@"\\server\lock"]) == true && saved.DisabledLockScreenFolders.Count == 1 && saved.EnabledLockScreenFolders.Count == 0
                && saved.ForLockScreen().EnabledFolders.Count == 0 && saved.ForLockScreen().MinimumWidthPercent == 50,
                "Save the lock screen folders separately and scan them with the shared filters");
            var savedTrayActions = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(saved));
            Check(savedTrayActions?.TraySingleClick == TrayClickAction.OpenSettings && savedTrayActions.TrayDoubleClick == TrayClickAction.DoNothing,
                "Save and reload the selected tray click actions");
            Check(savedTrayActions!.MinimizeToTray, "Save and reload minimize to tray");
            using (var reopenedSettings = new SettingsForm(savedTrayActions, _ => { }, () => { }, normal, loginStartup))
            {
                reopenedSettings.ShowInForeground();
                MinimizeWindow(reopenedSettings);
                Check(!reopenedSettings.Visible, "Apply saved minimize-to-tray behavior after reopening settings");
            }
            form.WindowState = FormWindowState.Maximized;
            MinimizeWindow(form);
            Check(!form.Visible, "Minimize hides settings when minimize to tray is enabled");
            form.ShowInForeground();
            Check(form.Visible && form.WindowState == FormWindowState.Maximized && tabs.SelectedIndex == 4,
                "Reopening from the tray restores the selected page and maximized window");
            form.WindowState = FormWindowState.Normal;
            minimizeToTray.Checked = false;
            saveButton.PerformClick();
            MinimizeWindow(form);
            Check(form.Visible && form.WindowState == FormWindowState.Minimized, "Saving a disabled checkbox restores taskbar minimization");
            form.ShowInForeground();
            tabs.SelectedIndex = 0;
            IEnumerable<Control> Descendants(Control root)
            {
                foreach (Control child in root.Controls)
                {
                    yield return child;
                    foreach (var descendant in Descendants(child)) yield return descendant;
                }
            }
            bool InteractiveControlsFit(Control root) => Descendants(root)
                .Where(control => control.Visible && control is Button or NumericUpDown or TextBox or CheckBox or ComboBox)
                .All(control =>
                {
                    var bounds = control.RectangleToScreen(control.ClientRectangle);
                    for (var parent = control.Parent; parent != null; parent = parent.Parent)
                        if (!parent.RectangleToScreen(parent.ClientRectangle).Contains(bounds))
                        {
                            Console.Error.WriteLine($"{control.Name} {bounds} in {parent.GetType().Name} {parent.RectangleToScreen(parent.ClientRectangle)}");
                            return false;
                        }
                    return true;
                });
            var wallpaperPath = Path.Combine(temporary, "wallpaper-preview.png");
            using (var source = new Bitmap(2000, 800))
            {
                using var graphics = Graphics.FromImage(source);
                graphics.Clear(Color.CornflowerBlue);
                source.Save(wallpaperPath);
            }
            using (var thumbnail = CurrentWallpapersForm.LoadThumbnail(wallpaperPath))
            using (var exclusive = File.Open(wallpaperPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Check(thumbnail.Size == new Size(1000, 400), "Wallpaper preview preserves aspect ratio and bounds memory use");
                Check(thumbnail.GetPixel(500, 200).ToArgb() == Color.CornflowerBlue.ToArgb(), "Detached wallpaper preview retains image contents while the source can be opened exclusively");
            }
            using (var chooser = new CurrentWallpapersForm([
                new("first", "Monitor 1 (2000 × 800, at 0, 0)", wallpaperPath),
                new("second", "Monitor 2 (1920 × 1080, at 2000, 0)", Path.Combine(temporary, "unavailable.png"))], normal))
            {
                chooser.Show();
                var imageList = Descendants(chooser).OfType<ListBox>().Single();
                var deleteButton = Descendants(chooser).OfType<Button>().Single(button => button.Text == "Delete file…");
                var imagePreview = Descendants(chooser).OfType<PictureBox>().Single();
                void PumpUntil(Func<bool> ready)
                {
                    var timeout = DateTime.UtcNow.AddSeconds(5);
                    while (!ready() && DateTime.UtcNow < timeout) { Application.DoEvents(); Thread.Sleep(10); }
                    Check(ready(), "Wallpaper preview finishes without blocking the UI");
                }
                PumpUntil(() => deleteButton.Enabled);
                Check(imagePreview.Image != null && Descendants(chooser).OfType<TextBox>().Single().Text == wallpaperPath,
                    "Wallpaper chooser shows the selected monitor's image and exact source path");
                chooser.Size = chooser.MinimumSize;
                Application.DoEvents();
                Check(InteractiveControlsFit(chooser), "Wallpaper chooser controls fit at minimum size");
                using var chooserPreview = new Bitmap(chooser.Width, chooser.Height);
                chooser.DrawToBitmap(chooserPreview, new Rectangle(Point.Empty, chooser.Size));
                chooserPreview.Save(Path.Combine(Path.GetTempPath(), "WallpaperChanger-current-wallpapers.png"));
                imageList.SelectedIndex = 1;
                PumpUntil(() => Descendants(chooser).OfType<Label>().Any(label => label.Text.StartsWith("Cannot preview")));
                Check(!deleteButton.Enabled && imagePreview.Image == null, "Unavailable wallpaper cannot be deleted using a stale preview");
                chooser.Close();
                Check(File.Exists(wallpaperPath) && chooser.DeletedPaths.Count == 0, "Closing the wallpaper chooser does not delete files");
                Check(!CurrentWallpapersForm.CanRecycle(@"\\nas\photos\image.jpg") && CurrentWallpapersForm.CanRecycle(Path.Combine(Environment.SystemDirectory, "x.png")),
                    "Network shares are treated as permanent deletion and local fixed drives as recyclable");
            }
            var sunsetPath = Path.Combine(temporary, "Dawn over the lake.png");
            using (var sunset = new Bitmap(1600, 900))
            {
                using var graphics = Graphics.FromImage(sunset);
                using var sky = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 1600, 900), Color.FromArgb(44, 62, 102), Color.FromArgb(232, 150, 92), 90f);
                graphics.FillRectangle(sky, 0, 0, 1600, 900);
                using var hills = new SolidBrush(Color.FromArgb(31, 47, 68));
                graphics.FillPolygon(hills, [new(0, 700), new(400, 520), new(800, 640), new(1200, 480), new(1600, 620), new(1600, 900), new(0, 900)]);
                sunset.Save(sunsetPath);
            }
            form.ShowWallpapers([new("Monitor 1", new Size(2560, 1440), sunsetPath), new("Monitor 2", new Size(1920, 1200), wallpaperPath)]);
            var tintDeadline = DateTime.UtcNow.AddSeconds(5);
            while (SettingsAppearance.Accent == SettingsAppearance.DefaultTintAccent && DateTime.UtcNow < tintDeadline) { Application.DoEvents(); Thread.Sleep(10); }
            Check(SettingsAppearance.Accent != SettingsAppearance.DefaultTintAccent, "Settings window takes its accent from the first monitor's wallpaper");
            form.ShowWallpapers([new("Monitor 1", new Size(2560, 1440), sunsetPath), new("Monitor 2", new Size(1920, 1200), Path.Combine(temporary, "missing.png"))]);
            var loadDeadline = DateTime.UtcNow.AddSeconds(5);
            while (form.LoadingWallpapers && DateTime.UtcNow < loadDeadline) { Application.DoEvents(); Thread.Sleep(10); }
            Check(!form.LoadingWallpapers, "Current wallpaper thumbnails finish loading, including a missing file");
            Check(InteractiveControlsFit(form), "Settings buttons and inputs fit within their containers");
            {
                var panel = Descendants(form).OfType<NowShowingPanel>().Single();
                var arrangementPath = Path.Combine(temporary, "monitor-order");
                var arrangement = new MonitorArrangement(arrangementPath);
                IReadOnlyList<string>? rearranged = null;
                form.MonitorsRearranged += ids => { rearranged = ids; arrangement.Save(ids); };
                void Mouse(string name, MouseButtons button, int x, int y) =>
                    typeof(Control).GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(panel, [new MouseEventArgs(button, 1, x, y, 0)]);
                var first = panel.Items[0].Id;
                Mouse("OnMouseDown", MouseButtons.Left, 5, 5);
                Mouse("OnMouseMove", MouseButtons.Left, 60, 5);
                Mouse("OnMouseMove", MouseButtons.Left, panel.Width - 5, 5);
                Mouse("OnMouseUp", MouseButtons.Left, panel.Width - 5, 5);
                Check(rearranged != null && rearranged[^1] == first && panel.Items[^1].Id == first,
                    "Dragging a monitor thumbnail to the right moves it after the other monitors");
                var arrangedMonitors = new[] { new WallpaperMonitor("Monitor 1", 2560, 1440), new WallpaperMonitor("Monitor 2", 1920, 1200) { Bounds = new Rectangle(2560, 0, 1920, 1200) } };
                Check(new MonitorArrangement(arrangementPath).Arrange(arrangedMonitors).Select(monitor => monitor.Id).SequenceEqual(["Monitor 2", "Monitor 1"]),
                    "Arranged monitor order is remembered across restarts");
                Check(new MonitorArrangement(Path.Combine(temporary, "no-order")).Arrange(arrangedMonitors.Reverse().ToArray()).Select(monitor => monitor.Id).SequenceEqual(["Monitor 1", "Monitor 2"]),
                    "Monitors never arranged follow Windows' left-to-right layout");
                rearranged = null;
                Mouse("OnMouseDown", MouseButtons.Left, 5, 5);
                Mouse("OnMouseUp", MouseButtons.Left, 6, 5);
                Check(rearranged == null, "Clicking a thumbnail without dragging leaves the order alone");
                NowShowingItem? deleteRequested = null;
                form.WallpaperDeleteRequested += item => deleteRequested = item;
                var bin = Point.Round(panel.DeleteButtonBounds(1).Location + new SizeF(panel.DeleteButtonBounds(1).Size) * 0.5f);
                Mouse("OnMouseMove", MouseButtons.None, bin.X, bin.Y);
                Mouse("OnMouseDown", MouseButtons.Left, bin.X, bin.Y);
                Mouse("OnMouseUp", MouseButtons.Left, bin.X, bin.Y);
                Check(deleteRequested == panel.Items[1] && rearranged == null,
                    "Clicking a thumbnail's delete button asks to delete that wallpaper without rearranging");
            }
            using var preview = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(preview, new Rectangle(0, 0, form.Width, form.Height));
            preview.Save(Path.Combine(Path.GetTempPath(), "WallpaperChanger-settings.png"));
            form.Size = form.MinimumSize;
            Application.DoEvents();
            using var compactPreview = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(compactPreview, new Rectangle(Point.Empty, form.Size));
            compactPreview.Save(Path.Combine(Path.GetTempPath(), "WallpaperChanger-settings-compact.png"));
            foreach (TabPage page in tabs.TabPages)
            {
                tabs.SelectedTab = page;
                Application.DoEvents();
                using var pagePreview = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(pagePreview, new Rectangle(Point.Empty, form.Size));
                pagePreview.Save(Path.Combine(Path.GetTempPath(), $"WallpaperChanger-settings-{page.Text.Replace(' ', '-')}.png"));
                Check(InteractiveControlsFit(form), $"{page.Text} controls fit at minimum window size");
            }
            // Application.Run installs this in the real app; the folder tree resumes on it after background loads.
            var previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            using var pathDialog = SettingsForm.CreatePathDialog(form.Font, [@"\\server\photos\summer"]);
            pathDialog.Show();
            Application.DoEvents();
            Check(InteractiveControlsFit(pathDialog), "Folder path dialog buttons and input fit without clipping");
            var folderTree = (TreeView)pathDialog.Controls.Find("FolderTree", true).Single();
            var pathBox = (TextBox)pathDialog.Controls.Find("FolderPath", true).Single();
            var addFolderButton = (Button)pathDialog.Controls.Find("AddFolder", true).Single();
            Check(folderTree.Nodes.Cast<TreeNode>().Any(node => node.Name == "ThisPC") && folderTree.Nodes.Cast<TreeNode>().Any(node => node.Name == "Network"),
                "Folder picker shows This PC and Network in a tree");
            pathBox.Text = "";
            Check(!addFolderButton.Enabled, "Add folder is disabled while no folder is chosen");
            var nestedFolder = Path.Combine(temporary, "nested");
            pathBox.Text = nestedFolder;
            var reveal = FolderPickerDialog.RevealAsync(pathDialog, nestedFolder);
            for (var wait = 0; wait < 200 && (!reveal.IsCompleted || pathBox.Text != nestedFolder || !string.Equals(folderTree.SelectedNode?.ToolTipText, nestedFolder, StringComparison.OrdinalIgnoreCase)); wait++)
            { Application.DoEvents(); Thread.Sleep(50); }
            if (!string.Equals(folderTree.SelectedNode?.ToolTipText, nestedFolder, StringComparison.OrdinalIgnoreCase))
                Console.Error.WriteLine($"reveal {reveal.Status} {reveal.Exception?.GetBaseException().Message} selected '{folderTree.SelectedNode?.FullPath}' tip '{folderTree.SelectedNode?.ToolTipText}' box '{pathBox.Text}' want '{nestedFolder}'");
            Check(string.Equals(folderTree.SelectedNode?.ToolTipText, nestedFolder, StringComparison.OrdinalIgnoreCase) && addFolderButton.Enabled,
                "Typing a path and pressing Enter reveals that folder in the tree");
            var networkNode = folderTree.Nodes.Cast<TreeNode>().Single(node => node.Name == "Network");
            networkNode.Expand();
            for (var wait = 0; wait < 100 && !networkNode.Nodes.Cast<TreeNode>().Any(node => node.Text == @"\\server\photos"); wait++) { Application.DoEvents(); Thread.Sleep(20); }
            Check(networkNode.Nodes.Cast<TreeNode>().Any(node => node.Text == @"\\server\photos"), "Network shares already in use are offered in the folder picker");
            Application.DoEvents();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            // Show the opening state for the preview: roots with This PC expanded.
            folderTree.CollapseAll();
            folderTree.Nodes.Cast<TreeNode>().Single(node => node.Name == "ThisPC").Expand();
            folderTree.SelectedNode = folderTree.Nodes[0];
            folderTree.Nodes[0].EnsureVisible();
            // TreeView contents are not captured by DrawToBitmap, so copy the dialog from the screen.
            pathDialog.TopMost = true;
            pathDialog.Activate();
            for (var paint = 0; paint < 10; paint++) { Application.DoEvents(); Thread.Sleep(30); }
            using var dialogPreview = new Bitmap(pathDialog.Width, pathDialog.Height);
            using (var screenCopy = Graphics.FromImage(dialogPreview)) screenCopy.CopyFromScreen(pathDialog.Location, Point.Empty, pathDialog.Size);
            dialogPreview.Save(Path.Combine(Path.GetTempPath(), "WallpaperChanger-folder-dialog.png"));
            pathDialog.Close();
            using var detailsDialog = SettingsForm.CreateFolderDetailsDialog(missingResult, form.Font);
            detailsDialog.Show();
            Application.DoEvents();
            Check(((TextBox)detailsDialog.Controls.Find("FolderDiagnosticText", true).Single()).Text.Contains("Windows error 3"), "Folder details view shows copyable error diagnostics");
            Check(InteractiveControlsFit(detailsDialog), "Folder diagnostics dialog controls fit without clipping");
            using var detailsPreview = new Bitmap(detailsDialog.Width, detailsDialog.Height);
            detailsDialog.DrawToBitmap(detailsPreview, new Rectangle(Point.Empty, detailsDialog.Size));
            detailsPreview.Save(Path.Combine(Path.GetTempPath(), "WallpaperChanger-folder-diagnostics.png"));
            detailsDialog.Close();
            form.Hide();
            Check(true, "Construct and render settings window");
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "WallpaperChanger-self-test.txt"), [$"PASS: {passed.Count(p => !p.StartsWith("SKIPPED"))} checks; {passed.Count(p => p.StartsWith("SKIPPED"))} skipped. No wallpapers were changed.", .. passed]);
        }
        finally
        {
            Directory.Delete(temporary, true);
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(startupTestKey, throwOnMissingSubKey: false);
        }
    }

    private static void MinimizeWindow(Form form)
    {
        SendMessage(form.Handle, 0x0112, (IntPtr)0xF020, IntPtr.Zero); // WM_SYSCOMMAND, SC_MINIMIZE
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
