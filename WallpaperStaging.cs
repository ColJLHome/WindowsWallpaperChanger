namespace WallpaperChanger;

internal sealed class WallpaperStaging(string directory)
{
    private readonly SemaphoreSlim copySlots = new(2, 2);

    internal static bool NeedsCopy(string path)
    {
        var root = Path.GetPathRoot(path);
        if (root == null) return false;
        if (root.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return true;
        if (root.StartsWith(@"\\?\", StringComparison.Ordinal)) root = root[4..];
        if (root.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        if (root.Length != 3 || root[1] != ':') return false;
        var drive = new DriveInfo(root).DriveType;
        // An unavailable mapped drive may no longer report Network. Try copying
        // unknown drives too, so a stale path never reaches Windows.
        return drive is DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown;
    }

    public async Task<string> PrepareAsync(string source)
    {
        using var queueCancellation = new CancellationTokenSource();
        var cancellation = queueCancellation.Token;
        var preparation = Task.Run(() => PrepareCoreAsync(source, cancellation));
        try { return await preparation.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            queueCancellation.Cancel();
            // Windows may leave a disconnected share read blocked beyond our timeout.
            _ = DiscardLateCopyAsync(preparation, source);
            throw new IOException("The network file took too long to prepare. The current wallpaper was kept.");
        }
    }

    private async Task<string> PrepareCoreAsync(string source, CancellationToken cancellation)
    {
        if (!NeedsCopy(source)) return source;
        await copySlots.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            return Copy(source);
        }
        finally { copySlots.Release(); }
    }

    private async Task DiscardLateCopyAsync(Task<string> preparation, string source)
    {
        try
        {
            var path = await preparation.ConfigureAwait(false);
            if (!string.Equals(path, source, StringComparison.OrdinalIgnoreCase)) Discard(path);
        }
        catch (Exception) { } // A timed-out copy has no result to use.
    }

    internal string Copy(string source)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + Path.GetExtension(source));
        try
        {
            using (var input = File.OpenRead(source))
            using (var output = File.Create(path))
                input.CopyTo(output);
            File.WriteAllText(path + ".source", source);
            return path;
        }
        catch
        {
            Discard(path);
            throw;
        }
    }

    public string OriginalPath(string path)
    {
        if (!IsOwnedCopy(path)) return path;
        try { return File.ReadAllText(path + ".source"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    public void Discard(string path)
    {
        if (!IsOwnedCopy(path)) return;
        try
        {
            File.Delete(path);
            File.Delete(path + ".source");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Prune(IReadOnlySet<string> inUse)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            var cutoff = DateTime.UtcNow.AddHours(-1);
            foreach (var path in Directory.EnumerateFiles(directory))
                if (IsOwnedCopy(path) && !inUse.Contains(path) && File.GetLastWriteTimeUtc(path) < cutoff)
                    Discard(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private bool IsOwnedCopy(string path) =>
        string.Equals(Path.GetDirectoryName(path), directory, StringComparison.OrdinalIgnoreCase)
        && Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _);
}
