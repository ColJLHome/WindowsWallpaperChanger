namespace WallpaperChanger;

internal sealed class WallpaperStaging(string directory)
{
    private const string CompositeHeader = "#composite";
    private static readonly TimeSpan PreparationTimeout = TimeSpan.FromSeconds(15);
    private readonly SemaphoreSlim copySlots = new(2, 2);
    // Overlap network transfers, but only hold one full-size decoded image at a time.
    private readonly SemaphoreSlim renderSlot = new(1, 1);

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

    // A local file for Windows to show on one monitor. Windows decodes a PNG
    // several times more slowly than a JPEG and re-encodes every wallpaper as
    // JPEG anyway, so other formats are converted to a full-size JPEG here.
    public Task<string> PrepareForWindowsAsync(string source, Color background, TimeSpan? timeout = null, CancellationToken owner = default)
    {
        if (IsJpeg(source)) return WithTimeoutAsync(token => PrepareCoreAsync(source, token), source, timeout, owner);
        return WithTimeoutAsync(async cancellation =>
        {
            var data = NeedsCopy(source) ? await ReadNetworkAsync(source, cancellation).ConfigureAwait(false) : null;
            await renderSlot.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                cancellation.ThrowIfCancellationRequested();
                using Stream input = data == null ? File.OpenRead(source) : new MemoryStream(data, writable: false);
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".jpg");
                try
                {
                    try { WallpaperComposer.Transcode(input, path, background, cancellation); }
                    catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException)
                    {
                        throw new WallpaperDecodeException(source, ex);
                    }
                    cancellation.ThrowIfCancellationRequested();
                    File.WriteAllText(path + ".source", source);
                    return path;
                }
                catch
                {
                    Discard(path);
                    throw;
                }
            }
            finally { renderSlot.Release(); }
        }, source, timeout, owner);
    }

    private static bool IsJpeg(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg";

    // Prefetch network sources, then stream local images one at a time as
    // the composite is drawn. No network read holds the renderer.
    // A composite prepared ahead of time can pass a longer timeout for slow network reads.
    public Task<string> ComposeAsync(IReadOnlyList<CompositePart> parts, WallpaperFit fit, Color background,
        TimeSpan? timeout = null, CancellationToken owner = default) =>
        WithTimeoutAsync(async cancellation =>
        {
            var loaded = await Task.WhenAll(parts.Select(async part =>
            {
                if (part.Crop != null) return part;
                var read = part.ReadFrom ?? part.Source;
                if (part.Kept && string.IsNullOrEmpty(read)) return part;
                if (!NeedsCopy(read)) return part;
                try { return part with { Image = await ReadNetworkAsync(read, cancellation).ConfigureAwait(false) }; }
                catch (Exception ex) when (part.Kept && ex is IOException or UnauthorizedAccessException)
                {
                    return part with { ReadFrom = "" };
                }
            })).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".jpg");
            try
            {
                await renderSlot.WaitAsync(cancellation).ConfigureAwait(false);
                try { WallpaperComposer.Render(path, loaded, fit, background, cancellation); }
                finally { renderSlot.Release(); }
                cancellation.ThrowIfCancellationRequested();
                var bounds = WallpaperComposer.VirtualBounds(parts.Select(part => part.Monitor));
                File.WriteAllLines(path + ".source", parts.Select(part => string.Join('\t', part.Monitor.Id, Format(part.Monitor.Bounds), part.Source))
                    .Prepend($"{CompositeHeader}\t{Format(bounds)}"));
                return path;
            }
            catch
            {
                Discard(path);
                throw;
            }
        }, null, timeout, owner);

    private async Task<string> WithTimeoutAsync(Func<CancellationToken, Task<string>> work, string? source, TimeSpan? timeout, CancellationToken owner)
    {
        using var queueCancellation = CancellationTokenSource.CreateLinkedTokenSource(owner);
        var cancellation = queueCancellation.Token;
        var preparation = Task.Run(() => work(cancellation), cancellation);
        try { return await preparation.WaitAsync(timeout ?? PreparationTimeout, owner).ConfigureAwait(false); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            queueCancellation.Cancel();
            // Windows may leave a disconnected share read blocked beyond our timeout.
            _ = DiscardLateCopyAsync(preparation, source);
            if (ex is OperationCanceledException) throw;
            throw new IOException("The network file took too long to prepare. The current wallpaper was kept.");
        }
    }

    private async Task<byte[]> ReadNetworkAsync(string source, CancellationToken cancellation)
    {
        await copySlots.WaitAsync(cancellation).ConfigureAwait(false);
        try { return await File.ReadAllBytesAsync(source, cancellation).ConfigureAwait(false); }
        finally { copySlots.Release(); }
    }

    private async Task<string> PrepareCoreAsync(string source, CancellationToken cancellation)
    {
        if (!NeedsCopy(source)) return source;
        await copySlots.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            return await CopyAsync(source, cancellation).ConfigureAwait(false);
        }
        finally { copySlots.Release(); }
    }

    private async Task DiscardLateCopyAsync(Task<string> preparation, string? source)
    {
        try
        {
            var path = await preparation.ConfigureAwait(false);
            if (!string.Equals(path, source, StringComparison.OrdinalIgnoreCase)) Discard(path);
        }
        catch (Exception) { } // A timed-out copy has no result to use.
    }

    internal async Task<string> CopyAsync(string source, CancellationToken cancellation = default)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + Path.GetExtension(source));
        try
        {
            using (var input = File.OpenRead(source))
            using (var output = File.Create(path))
                await input.CopyToAsync(output, cancellation).ConfigureAwait(false);
            File.WriteAllText(path + ".source", source);
            return path;
        }
        catch
        {
            Discard(path);
            throw;
        }
    }

    // The original image shown on a monitor. A spanned composite records one
    // original per monitor; a staged copy records a single original.
    public string OriginalPath(string displayed, string monitorId)
    {
        if (!IsOwnedCopy(displayed)) return displayed;
        var lines = ReadSidecar(displayed);
        if (lines == null) return "";
        if (!IsComposite(lines)) return string.Join("", lines);
        return CompositeEntry(lines, monitorId)?.Source ?? "";
    }

    public bool IsComposite(string displayed) => IsOwnedCopy(displayed) && ReadSidecar(displayed) is { } lines && IsComposite(lines);

    // When a paused monitor keeps its picture, copy its pixels from the current
    // composite if the monitor still occupies the same screen area.
    public CompositeCrop? CropFor(string displayed, WallpaperMonitor monitor)
    {
        if (!IsOwnedCopy(displayed) || ReadSidecar(displayed) is not { } lines || !IsComposite(lines)) return null;
        if (!TryParse(lines[0].Split('\t').ElementAtOrDefault(1), out var bounds)) return null;
        if (CompositeEntry(lines, monitor.Id) is not { } entry || entry.Bounds != monitor.Bounds) return null;
        var area = monitor.Bounds;
        area.Offset(-bounds.X, -bounds.Y);
        return new(displayed, area);
    }

    private static bool IsComposite(string[] lines) => lines.Length > 0 && lines[0].StartsWith(CompositeHeader + "\t", StringComparison.Ordinal);

    private static (Rectangle Bounds, string Source)? CompositeEntry(string[] lines, string monitorId)
    {
        foreach (var line in lines.Skip(1))
        {
            var fields = line.Split('\t', 3);
            if (fields.Length == 3 && string.Equals(fields[0], monitorId, StringComparison.OrdinalIgnoreCase) && TryParse(fields[1], out var bounds))
                return (bounds, fields[2]);
        }
        return null;
    }

    private static string[]? ReadSidecar(string path)
    {
        try { return File.ReadAllLines(path + ".source"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string Format(Rectangle r) => $"{r.X},{r.Y},{r.Width},{r.Height}";

    private static bool TryParse(string? text, out Rectangle rectangle)
    {
        rectangle = default;
        var values = text?.Split(',');
        if (values is not { Length: 4 } || !values.All(v => int.TryParse(v, out _))) return false;
        rectangle = new(int.Parse(values[0]), int.Parse(values[1]), int.Parse(values[2]), int.Parse(values[3]));
        return true;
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
