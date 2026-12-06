using System.Drawing.Drawing2D;

namespace WallpaperChanger;

internal sealed record NowShowingItem(string Monitor, Size Resolution, string Path, string? LocalPreview = null);

// Each monitor's current wallpaper as a thumbnail at the monitor's real
// proportions, with the picture's name, folder and monitor written underneath,
// and a thin bar along the bottom counting down to the next change.
internal sealed class NowShowingPanel : Control
{
    private const int ThumbHeight = 76, MinColumn = 180, Gap = 28, BarHeight = 3;
    private readonly List<NowShowingItem> items = [];
    private readonly List<Bitmap?> images = [];
    private readonly List<bool> failed = [];
    private readonly System.Windows.Forms.Timer clock = new() { Interval = 1000 };
    private readonly Font nameFont;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<(DateTime NextUtc, TimeSpan Interval)>? Schedule { get; set; }
    public IReadOnlyList<NowShowingItem> Items => items;

    public NowShowingPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
        AccessibleName = "Current wallpapers";
        nameFont = new Font("Segoe UI Semibold", 10f);
        clock.Tick += (_, _) => Invalidate();
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var scale = SettingsAppearance.Scale(this);
        var lines = TextRenderer.MeasureText("Ag", nameFont).Height + 1 + 2 * TextRenderer.MeasureText("Ag", Font).Height;
        return new Size(proposedSize.Width, (int)Math.Ceiling((ThumbHeight + 8 + 12 + BarHeight) * scale) + lines);
    }

    protected override void OnVisibleChanged(EventArgs e) { clock.Enabled = Visible; base.OnVisibleChanged(e); }

    public void SetItems(IEnumerable<NowShowingItem> shown)
    {
        foreach (var image in images) image?.Dispose();
        items.Clear(); images.Clear(); failed.Clear();
        foreach (var item in shown) { items.Add(item); images.Add(null); failed.Add(false); }
        AccessibleDescription = string.Join("; ", items.Select(item => $"{item.Monitor}: {System.IO.Path.GetFileName(item.Path)}"));
        Invalidate();
    }

    public void SetImage(int index, Bitmap? image)
    {
        if (index < 0 || index >= items.Count) { image?.Dispose(); return; }
        images[index]?.Dispose();
        images[index] = image;
        failed[index] = image == null;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(SettingsAppearance.EffectiveBackColor(Parent));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        var scale = SettingsAppearance.Scale(this);
        var line = TextRenderer.MeasureText("Ag", Font).Height;
        var nameLine = TextRenderer.MeasureText("Ag", nameFont).Height;
        if (items.Count == 0)
        {
            TextRenderer.DrawText(g, "Your wallpapers appear here after the first change.", Font,
                new Rectangle(0, 0, Width, (int)(ThumbHeight * scale)), SettingsAppearance.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        else
        {
            // Size every thumbnail by the same factor so the monitors keep their relative sizes.
            var tallest = Math.Max(1, items.Max(item => item.Resolution.Height));
            var k = ThumbHeight * scale / tallest;
            float Column(NowShowingItem item, float factor) => Math.Max(item.Resolution.Width * k * factor, MinColumn * scale * factor);
            var total = items.Sum(item => Column(item, 1)) + Gap * scale * (items.Count - 1);
            var fit = Math.Min(1f, Width / Math.Max(1f, total));
            var x = 0f;
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var thumb = new RectangleF(x, 0, item.Resolution.Width * k * fit, item.Resolution.Height * k * fit);
                DrawThumbnail(g, thumb, images[i], failed[i], scale);
                var column = Column(item, fit);
                var textX = (int)x;
                var textY = (int)(thumb.Bottom + 8 * scale);
                var width = (int)column;
                var name = System.IO.Path.GetFileNameWithoutExtension(item.Path);
                TextRenderer.DrawText(g, name, nameFont, new Rectangle(textX, textY, width, nameLine), SettingsAppearance.Ink,
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                textY += nameLine + 1;
                TextRenderer.DrawText(g, System.IO.Path.GetDirectoryName(item.Path) ?? "", Font, new Rectangle(textX, textY, width, line), SettingsAppearance.Muted,
                    TextFormatFlags.SingleLine | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix);
                textY += line;
                TextRenderer.DrawText(g, $"{item.Monitor}, {item.Resolution.Width:N0} × {item.Resolution.Height:N0}", Font,
                    new Rectangle(textX, textY, width, line), SettingsAppearance.Muted, TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                x += column + Gap * scale * fit;
            }
        }
        DrawCountdown(g, scale);
    }

    private static void DrawThumbnail(Graphics g, RectangleF bounds, Bitmap? image, bool failed, float scale)
    {
        using var path = SettingsAppearance.Rounded(bounds, 4 * scale);
        var state = g.Save();
        g.SetClip(path);
        if (image != null)
        {
            // Cover the monitor's shape, cropping the image's overflow evenly.
            var ratio = Math.Max(bounds.Width / image.Width, bounds.Height / image.Height);
            var size = new SizeF(image.Width * ratio, image.Height * ratio);
            g.DrawImage(image, new RectangleF(bounds.X + (bounds.Width - size.Width) / 2, bounds.Y + (bounds.Height - size.Height) / 2, size.Width, size.Height));
        }
        else
        {
            using var fill = new SolidBrush(SettingsAppearance.Surface);
            g.FillRectangle(fill, bounds);
            TextRenderer.DrawText(g, failed ? "No preview" : "Loading…", SystemFonts.MessageBoxFont, Rectangle.Round(bounds), SettingsAppearance.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
        g.Restore(state);
        using var pen = new Pen(Color.FromArgb(60, 255, 255, 255));
        g.DrawPath(pen, path);
    }

    private void DrawCountdown(Graphics g, float scale)
    {
        var height = BarHeight * scale;
        var track = new RectangleF(0, Height - height - 1, Width - 1, height);
        using (var path = SettingsAppearance.Rounded(track, height / 2))
        using (var brush = new SolidBrush(SettingsAppearance.Border))
            g.FillPath(brush, path);
        if (Schedule?.Invoke() is not { } schedule || schedule.Interval <= TimeSpan.Zero) return;
        var remaining = schedule.NextUtc - DateTime.UtcNow;
        var elapsed = 1 - Math.Clamp(remaining / schedule.Interval, 0, 1);
        if (elapsed <= 0) return;
        var done = track with { Width = (float)(track.Width * elapsed) };
        using (var path = SettingsAppearance.Rounded(done, height / 2))
        using (var brush = new SolidBrush(SettingsAppearance.Accent))
            g.FillPath(brush, path);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            clock.Dispose();
            nameFont.Dispose();
            foreach (var image in images) image?.Dispose();
            images.Clear();
        }
        base.Dispose(disposing);
    }
}
