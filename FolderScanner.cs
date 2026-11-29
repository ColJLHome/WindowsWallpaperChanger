namespace WallpaperChanger;

internal sealed record FolderResult(string Path, bool Available, string[] Images, string Detail)
{
    public IReadOnlyDictionary<string, Size> ImageSizes { get; init; } = new Dictionary<string, Size>(StringComparer.OrdinalIgnoreCase);
    public bool IsScanning { get; init; }
    public bool HasWarnings { get; init; }
    public string Diagnostics { get; init; } = "No scan diagnostics recorded yet.";
}

internal sealed class FolderScanner(Func<Func<FolderResult>, Task<FolderResult>>? startScan = null, ImageCatalog? catalog = null)
{
    private readonly Func<Func<FolderResult>, Task<FolderResult>> startScan = startScan ?? (scan => Task.Run(scan));
    private sealed record PendingScan(bool Recursive, string FilterKey, FolderScanProgress Progress, Task<FolderResult> Job);
    private readonly Dictionary<string, PendingScan> pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".bmp" };

    public async Task<FolderResult[]> ScanAsync(Settings settings, IReadOnlyList<WallpaperMonitor> monitors, bool waitForProgress = true)
    {
        // Keep at most one outstanding scan per location, even when an SMB call stalls.
        var jobs = settings.Folders.Select(path => ScanWithTimeoutAsync(path, settings.IncludeSubfolders, monitors, settings.MinimumWidthPercent, settings.MinimumHeightPercent, waitForProgress)).ToArray();
        return await Task.WhenAll(jobs);
    }

    private async Task<FolderResult> ScanWithTimeoutAsync(string path, bool recursive, IReadOnlyList<WallpaperMonitor> monitors, int widthPercent, int heightPercent, bool waitForProgress)
    {
        var filterKey = $"{widthPercent}:{heightPercent}:" + string.Join(";", monitors.Select(monitor => $"{monitor.Width}x{monitor.Height}"));
        if (!pending.TryGetValue(path, out var job))
        {
            var progress = new FolderScanProgress(path, recursive);
            job = new(recursive, filterKey, progress, startScan(() => Scan(path, recursive, monitors, widthPercent, heightPercent, progress, catalog)));
            pending[path] = job;
        }
        // The tray polls snapshots without waiting, so slow network reads cannot
        // hold up scheduled or manual wallpaper changes. Diagnostics can still wait.
        if (!job.Job.IsCompleted && (!waitForProgress || await Task.WhenAny(job.Job, Task.Delay(TimeSpan.FromSeconds(5))) != job.Job))
        {
            var snapshot = job.Progress.Snapshot(true);
            // A retained job may have been started with different size settings.
            // Keep its progress visible without using candidates from the old filter.
            return job.Recursive == recursive && job.FilterKey == filterKey ? snapshot
                : snapshot with { Images = [], ImageSizes = new Dictionary<string, Size>(), Detail = "Finishing previous scan before applying new settings" };
        }
        pending.Remove(path);
        if (job.Recursive != recursive || job.FilterKey != filterKey)
            return await ScanWithTimeoutAsync(path, recursive, monitors, widthPercent, heightPercent, waitForProgress);
        return await job.Job;
    }

    internal static FolderResult Scan(string path, bool recursive, IReadOnlyList<WallpaperMonitor>? monitors = null, int widthPercent = 0, int heightPercent = 0, FolderScanProgress? progress = null, ImageCatalog? catalog = null)
    {
        progress ??= new(path, recursive);
        var filterBySize = widthPercent > 0 || heightPercent > 0;
        bool TooSmall(Size size) => filterBySize && (monitors == null ||
            !monitors.Any(monitor => WallpaperSelection.MeetsMinimum(size, monitor, widthPercent, heightPercent)));
        var previous = new Dictionary<string, CatalogImage>(StringComparer.OrdinalIgnoreCase);
        var observed = new Dictionary<string, CatalogImage>(StringComparer.OrdinalIgnoreCase);
        var unverified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (catalog != null)
        {
            progress.Operation("Load image catalog", path);
            previous = catalog.Load(path);
            progress.UseCachedImages(previous.Values.Where(image => image.ArchivedAt == null &&
                (recursive || InRoot(image.Path)) && image.Dimensions is Size size && !TooSmall(size)));
        }
        var directories = new Stack<string>();
        directories.Push(path);
        while (directories.TryPop(out var directory))
        {
            try
            {
                progress.Operation("List files", directory);
                using var files = new DirectoryInfo(directory).EnumerateFiles().GetEnumerator();
                var hasFile = files.MoveNext();
                progress.FolderRead(directory);
                while (hasFile)
                {
                    var entry = files.Current;
                    var file = entry.FullName;
                    if (Extensions.Contains(entry.Extension))
                    {
                        if (catalog != null || filterBySize)
                        {
                            var record = new CatalogImage(file, null, null, null);
                            try
                            {
                                progress.Operation("Read image dimensions", file);
                                if (catalog != null)
                                    record = record with { Length = entry.Length, Modified = entry.LastWriteTimeUtc.Ticks };
                                var size = previous.TryGetValue(file, out var cached) && cached.Dimensions is Size known &&
                                    cached.Length == record.Length && cached.Modified == record.Modified ? known : ReadDimensions(file);
                                record = record with { Dimensions = size };
                                progress.ImageChecked(file, size, TooSmall(size));
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
                            {
                                // GDI+ also uses OutOfMemoryException for invalid image data.
                                progress.Error(file, "Read image dimensions", ex, imageError: true);
                            }
                            if (catalog != null) observed[file] = record;
                        }
                        else progress.ImageChecked(file, null);
                    }
                    progress.Operation("List files", directory);
                    hasFile = files.MoveNext();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                unverified.Add(directory);
                progress.Error(directory, "List files", ex);
            }
            if (!recursive) continue;
            try
            {
                progress.Operation("List subfolders", directory);
                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    try
                    {
                        progress.Operation("Read subfolder attributes", child);
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) directories.Push(child);
                        else unverified.Add(child);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        unverified.Add(child);
                        progress.Error(child, "Read subfolder attributes", ex);
                    }
                    progress.Operation("List subfolders", directory);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                unverified.Add(directory);
                progress.Error(directory, "List subfolders", ex);
            }
        }
        if (catalog != null)
        {
            progress.Operation("Save image catalog", path);
            var excluded = unverified.Select(Path.TrimEndingDirectorySeparator)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            catalog.SaveScan(path, previous, observed, Covered, DateTimeOffset.UtcNow);

            bool Covered(string file)
            {
                if (unverified.Contains(path)) return false;
                if (!recursive && !InRoot(file)) return false;
                for (var parent = Path.GetDirectoryName(file); parent != null; parent = Path.GetDirectoryName(parent))
                    if (excluded.Contains(parent)) return false;
                return true;
            }
        }
        return progress.Snapshot(false);

        bool InRoot(string file) => string.Equals(Path.GetDirectoryName(file),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), StringComparison.OrdinalIgnoreCase);
    }

    private static Size ReadDimensions(string file)
    {
        using var stream = File.OpenRead(file);
        using var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
        return new(image.Width, image.Height);
    }
}
