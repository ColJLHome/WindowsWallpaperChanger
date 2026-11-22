namespace WallpaperChanger;

internal sealed record FolderResult(string Path, bool Available, string[] Images, string Detail);

internal sealed class FolderScanner
{
    private readonly Dictionary<string, Task<FolderResult>> pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".bmp" };

    public async Task<FolderResult[]> ScanAsync(Settings settings)
    {
        // Keep at most one outstanding scan per location, even when an SMB call stalls.
        var jobs = settings.Folders.Select(path => ScanWithTimeoutAsync(path, settings.IncludeSubfolders)).ToArray();
        return await Task.WhenAll(jobs);
    }

    private async Task<FolderResult> ScanWithTimeoutAsync(string path, bool recursive)
    {
        if (!pending.TryGetValue(path, out var job))
        {
            job = Task.Run(() => Scan(path, recursive));
            pending[path] = job;
        }
        if (await Task.WhenAny(job, Task.Delay(TimeSpan.FromSeconds(5))) != job)
            return new(path, false, [], "Location is not responding (retrying automatically)");
        pending.Remove(path);
        return await job;
    }

    internal static FolderResult Scan(string path, bool recursive)
    {
        var images = new List<string>();
        var errors = new List<string>();
        var directories = new Stack<string>();
        directories.Push(path);
        while (directories.TryPop(out var directory))
        {
            try
            {
                images.AddRange(Directory.GetFiles(directory).Where(file => Extensions.Contains(Path.GetExtension(file))));
                if (recursive)
                    foreach (var child in Directory.GetDirectories(directory))
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) directories.Push(child);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                errors.Add(ex.Message);
            }
        }
        return new(path, errors.Count == 0, images.ToArray(), errors.Count == 0 ? $"{images.Count:N0} images" : errors[0]);
    }
}
