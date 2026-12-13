using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace WallpaperChanger;

internal sealed class FolderScanProgress
{
    private readonly string path;
    private readonly bool recursive;
    private readonly object gate = new();
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private readonly List<string> images = [];
    private readonly Dictionary<string, Size> sizes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Size?> cached = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> issues = [];
    private bool rootAccessible;
    private int foldersChecked, imagesChecked, tooSmall, unreadable, folderErrors;
    private string operation = "Starting scan", currentPath;
    private string context = "Account and drive information pending.";
    private FolderResult? candidates;

    public FolderScanProgress(string path, bool recursive, FolderResult? previous = null)
    {
        this.path = currentPath = path;
        this.recursive = recursive;
        candidates = previous;
    }

    // Run the potentially blocking drive lookup on the scan worker, never in a UI poll.
    public void CollectDiagnostics()
    {
        Operation("Check drive mapping", path);
        using var identity = WindowsIdentity.GetCurrent();
        var details = $"Process account: {Environment.UserDomainName}\\{Environment.UserName}\r\n"
            + $"Running elevated: {new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)}\r\n"
            + MappingDescription(path);
        lock (gate)
        {
            context = details;
            if (candidates is { } previous)
                foreach (var image in previous.Images)
                    cached[image] = previous.ImageSizes.TryGetValue(image, out var size) ? size : null;
        }
    }

    public void Operation(string description, string location)
    {
        lock (gate) { operation = description; currentPath = location; }
    }

    public void FolderRead(string location)
    {
        lock (gate)
        {
            foldersChecked++;
            if (string.Equals(location, path, StringComparison.OrdinalIgnoreCase)) rootAccessible = true;
        }
    }

    public void ImageChecked(string file, Size? size, bool belowMinimum = false)
    {
        lock (gate)
        {
            cached.Remove(file);
            candidates = null;
            imagesChecked++;
            if (belowMinimum) { tooSmall++; return; }
            images.Add(file);
            if (size.HasValue) sizes[file] = size.Value;
        }
    }

    public void UseCachedImages(IEnumerable<CatalogImage> candidates)
    {
        foreach (var image in candidates)
            if (image.Dimensions is Size size)
                lock (gate)
                {
                    cached[image.Path] = size;
                    this.candidates = null;
                }
    }

    public void Error(string location, string step, Exception exception, bool imageError = false)
    {
        lock (gate)
        {
            if (imageError) { cached.Remove(location); candidates = null; unreadable++; imagesChecked++; }
            else folderErrors++;
            if (issues.Count < 20) issues.Add($"{step}: {location}\r\n{DescribeError(exception)}");
        }
    }

    internal static string DescribeError(Exception exception)
    {
        var code = (uint)exception.HResult;
        var native = (code & 0xFFFF0000) == 0x80070000 ? $"; Windows error {code & 0xFFFF}" : "";
        return $"{exception.GetType().Name}: {exception.Message} (HRESULT 0x{code:X8}{native})";
    }

    public FolderResult Snapshot(bool scanning)
    {
        lock (gate)
        {
            var summary = $"{images.Count:N0} images";
            if (tooSmall > 0) summary += $"; {tooSmall:N0} below minimum size";
            if (unreadable > 0) summary += $"; {unreadable:N0} unreadable";
            if (folderErrors > 0) summary += $"; {folderErrors:N0} folder error(s)";
            if (scanning) summary = $"Scanning: {candidates?.Images.Length ?? images.Count + cached.Count:N0} images; {foldersChecked:N0} folders checked";
            else if (!rootAccessible) summary = "Cannot read folder; open Folder details";

            var details = new StringBuilder();
            details.AppendLine($"Folder: {path}");
            details.AppendLine($"Checked: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
            details.AppendLine(context);
            details.AppendLine($"Status: {(scanning ? rootAccessible ? "Accessible; still scanning" : "Still scanning; availability not yet confirmed" : rootAccessible ? folderErrors > 0 ? "Accessible with folder errors" : "Accessible" : "Unavailable")}");
            details.AppendLine($"Root folder enumeration: {(rootAccessible ? "Succeeded" : scanning ? "Not yet confirmed" : "Failed")}");
            details.AppendLine($"Include subfolders: {recursive}");
            details.AppendLine($"Elapsed: {elapsed.Elapsed.TotalSeconds:N1} seconds");
            details.AppendLine($"Folders read: {foldersChecked:N0}; images checked: {imagesChecked:N0}");
            details.AppendLine(summary);
            details.AppendLine($"{(scanning ? "Current" : "Last")} operation: {operation}\r\nPath: {currentPath}");
            details.AppendLine();
            if (scanning)
                details.AppendLine("The scan is continuing in the background. Large collections and network image-size checks can take longer than five seconds. The same scan is reused; another scan is not started for this folder.");
            if (folderErrors > 0 && rootAccessible)
                details.AppendLine("The selected folder is accessible. Some contents could not be read; images already found can still be used. Check the exact paths below or turn off Include subfolders to isolate the problem.");
            if (!rootAccessible && !scanning)
                details.AppendLine("Check this path using the process account shown above. Mapped drives can differ between normal and elevated apps; use the UNC network path if the drive is absent in this session. Check share permissions, credentials, and VPN/network access.");
            if (issues.Count > 0)
            {
                details.AppendLine("\r\nErrors (first 20):");
                details.AppendLine(string.Join("\r\n\r\n", issues));
            }
            if (!scanning || candidates == null)
            {
                var snapshotSizes = new Dictionary<string, Size>(sizes, StringComparer.OrdinalIgnoreCase);
                if (scanning)
                    foreach (var image in cached)
                        if (image.Value is Size size) snapshotSizes[image.Key] = size;
                candidates = new(path, rootAccessible, scanning ? images.Concat(cached.Keys).ToArray() : images.ToArray(), summary)
                {
                    ImageSizes = snapshotSizes
                };
            }
            return candidates with
            {
                Available = rootAccessible, Detail = summary, IsScanning = scanning,
                HasWarnings = folderErrors > 0, Diagnostics = details.ToString()
            };
        }
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);

    private static string MappingDescription(string folder)
    {
        if (folder.StartsWith(@"\\")) return "Network path: UNC (no mapped drive required)";
        var root = Path.GetPathRoot(folder);
        if (root is not { Length: >= 2 } || root[1] != ':') return "Drive mapping: not applicable";
        var buffer = new StringBuilder(32768);
        var length = buffer.Capacity;
        var code = WNetGetConnection(root[..2], buffer, ref length);
        if (code == 0) return $"Drive mapping: {root[..2]} -> {buffer}\r\nNetwork path: {buffer}{folder[2..]}";
        var driveType = new DriveInfo(root).DriveType;
        if (driveType is DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram)
            return $"Drive: {root[..2]} ({driveType}; no network mapping needed)";
        return $"Drive mapping: no active network mapping reported for {root[..2]} (Windows error {code}: {new Win32Exception(code).Message}). Local drives do not need a network mapping.";
    }
}
