using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace WallpaperChanger;

// Values match DESKTOP_WALLPAPER_POSITION.
internal enum WallpaperFit { Center = 0, Tile = 1, Stretch = 2, Fit = 3, Fill = 4, Span = 5 }

// One monitor's slice of a spanned wallpaper. Source is the original image
// recorded for the monitor; ReadFrom can name a local copy of the same picture.
// Crop instead copies the same screen area from an earlier composite. A kept
// part whose image cannot be read shows the desktop background colour.
internal sealed record CompositePart(WallpaperMonitor Monitor, string Source, string? ReadFrom = null, CompositeCrop? Crop = null, bool Kept = false)
{
    public byte[]? Image { get; init; }
}

internal sealed record CompositeCrop(string CompositePath, Rectangle Area);

internal sealed class WallpaperDecodeException(string source, Exception cause)
    : IOException($"Could not decode {Path.GetFileName(source)}.", cause)
{
    public string SourcePath { get; } = source;
}

// Windows recalculates the automatic accent colour and re-themes every window
// after each SetWallpaper call. Rendering all monitors into one spanned image
// replaces one call per monitor with a single call per rotation.
internal static class WallpaperComposer
{
    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);

    // Windows positions a spanned wallpaper across the bounding box of all monitors.
    public static Rectangle VirtualBounds(IEnumerable<WallpaperMonitor> monitors) =>
        monitors.Select(monitor => monitor.Bounds).Aggregate(Rectangle.Union);

    public static void Render(string path, IReadOnlyList<CompositePart> parts, WallpaperFit fit, Color background, CancellationToken cancellation)
    {
        var bounds = VirtualBounds(parts.Select(part => part.Monitor));
        using var composite = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(composite))
        {
            graphics.Clear(background);
            foreach (var part in parts)
            {
                cancellation.ThrowIfCancellationRequested();
                var area = part.Monitor.Bounds;
                area.Offset(-bounds.X, -bounds.Y);
                graphics.SetClip(area);
                if (part.Crop is { } crop) DrawCrop(graphics, crop, area);
                else
                {
                    var source = part.ReadFrom ?? part.Source;
                    if (part.Kept && string.IsNullOrEmpty(source)) continue;
                    try
                    {
                        using Stream stream = part.Image == null ? File.OpenRead(source) : new MemoryStream(part.Image, writable: false);
                        DrawImage(graphics, stream, area, fit);
                    }
                    catch (Exception ex) when (part.Kept && ex is IOException or UnauthorizedAccessException) { }
                    catch (Exception ex) when (!part.Kept && ex is ArgumentException or OutOfMemoryException)
                    {
                        throw new WallpaperDecodeException(part.Source, ex);
                    }
                }
            }
        }
        cancellation.ThrowIfCancellationRequested();
        Save(composite, path);
    }

    // Re-encodes one image as JPEG at its own size. Windows still applies the fit.
    // Transparent areas show the desktop background colour, as they would on screen.
    public static void Transcode(Stream stream, string path, Color background, CancellationToken cancellation)
    {
        var plainRgb = PngHeader.IsPlainRgb(stream);
        using var image = Image.FromStream(stream, false, false);
        cancellation.ThrowIfCancellationRequested();
        if (plainRgb && image is Bitmap bitmap && bitmap.PixelFormat == PixelFormat.Format24bppRgb
            && !bitmap.PropertyIdList.Contains(0x0112))
        {
            // Wrap the decoded pixels without drawing a second full-size bitmap.
            // Saving the source directly can carry its private metadata into the JPEG.
            var bits = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, bitmap.PixelFormat);
            try
            {
                cancellation.ThrowIfCancellationRequested();
                using var pixels = new Bitmap(bitmap.Width, bitmap.Height, bits.Stride, bits.PixelFormat, bits.Scan0);
                Save(pixels, path);
            }
            finally { bitmap.UnlockBits(bits); }
            return;
        }
        ApplyOrientation(image);
        using var opaque = new Bitmap(image.Width, image.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(opaque))
        {
            graphics.Clear(background);
            Draw(graphics, image, new Rectangle(Point.Empty, image.Size), new Rectangle(Point.Empty, image.Size));
        }
        cancellation.ThrowIfCancellationRequested();
        Save(opaque, path);
    }

    private static void Save(Bitmap bitmap, string path)
    {
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, 95L);
        bitmap.Save(path, Jpeg, parameters);
    }

    private static void DrawCrop(Graphics graphics, CompositeCrop crop, Rectangle area)
    {
        using var stream = File.OpenRead(crop.CompositePath);
        using var image = Image.FromStream(stream, false, false);
        Draw(graphics, image, area, crop.Area);
    }

    private static void DrawImage(Graphics graphics, Stream stream, Rectangle area, WallpaperFit fit)
    {
        var plainRgb = PngHeader.IsPlainRgb(stream);
        using var image = Image.FromStream(stream, false, false);
        ApplyOrientation(image);
        var size = image.Size;
        if (fit == WallpaperFit.Tile)
        {
            using var brush = new TextureBrush(image, WrapMode.Tile);
            brush.TranslateTransform(area.X, area.Y);
            graphics.FillRectangle(brush, area);
            return;
        }
        var scale = fit switch
        {
            WallpaperFit.Fit => Math.Min((double)area.Width / size.Width, (double)area.Height / size.Height),
            WallpaperFit.Center => 1d,
            WallpaperFit.Stretch => 1d,
            _ => Math.Max((double)area.Width / size.Width, (double)area.Height / size.Height),
        };
        var target = fit == WallpaperFit.Stretch ? area : CenteredRectangle(area, size.Width * scale, size.Height * scale);
        if (plainRgb && target.Size == size && image.PixelFormat == PixelFormat.Format24bppRgb)
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImageUnscaled(image, target.Location);
            return;
        }
        Draw(graphics, image, target, new Rectangle(Point.Empty, size));
    }

    private static Rectangle CenteredRectangle(Rectangle area, double width, double height)
    {
        var w = (int)Math.Round(width);
        var h = (int)Math.Round(height);
        return new(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    private static void Draw(Graphics graphics, Image image, Rectangle target, Rectangle source)
    {
        var unscaled = target.Size == source.Size;
        // Opaque pixels can be copied instead of blended over the background.
        graphics.CompositingMode = Image.IsAlphaPixelFormat(image.PixelFormat) ? CompositingMode.SourceOver : CompositingMode.SourceCopy;
        // A 1:1 copy needs no filtering; scaled images use the highest quality filter.
        graphics.InterpolationMode = unscaled ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = unscaled ? PixelOffsetMode.Half : PixelOffsetMode.HighQuality;
        graphics.CompositingQuality = CompositingQuality.HighSpeed;
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY); // Avoid dark seams at scaled edges.
        graphics.DrawImage(image, target, source.X, source.Y, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
    }

    private static void ApplyOrientation(Image image)
    {
        const int OrientationTag = 0x0112;
        if (!image.PropertyIdList.Contains(OrientationTag)) return;
        var value = image.GetPropertyItem(OrientationTag)?.Value;
        if (value is not { Length: >= 2 }) return;
        var flip = BitConverter.ToUInt16(value, 0) switch
        {
            2 => RotateFlipType.RotateNoneFlipX,
            3 => RotateFlipType.Rotate180FlipNone,
            4 => RotateFlipType.Rotate180FlipX,
            5 => RotateFlipType.Rotate90FlipX,
            6 => RotateFlipType.Rotate90FlipNone,
            7 => RotateFlipType.Rotate270FlipX,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone,
        };
        if (flip != RotateFlipType.RotateNoneFlipNone) image.RotateFlip(flip);
    }
}

// Spanned wallpapers set Windows to Span. Remember the fit the user chose in
// Windows so each monitor keeps that look, and restore it for single monitors.
internal sealed class FitPreference(string path)
{
    private WallpaperFit? stored;
    private bool loaded;

    public WallpaperFit? Stored
    {
        get
        {
            if (loaded) return stored;
            loaded = true;
            try { stored = Enum.TryParse<WallpaperFit>(File.ReadAllText(path).Trim(), out var fit) && fit != WallpaperFit.Span ? fit : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return stored;
        }
    }

    // A non-Span position was chosen outside this app and becomes the preference.
    public WallpaperFit Resolve(WallpaperFit current)
    {
        if (current == WallpaperFit.Span) return Stored ?? WallpaperFit.Fill;
        if (Stored != current)
        {
            stored = current;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, current.ToString());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return current;
    }
}
