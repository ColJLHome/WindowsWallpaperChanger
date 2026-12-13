using System.Drawing.Drawing2D;

namespace WallpaperChanger;

internal sealed record NowShowingItem(string Monitor, Size Resolution, string Path, string? LocalPreview = null, string? MonitorId = null)
{
    public string Id => MonitorId ?? Monitor;
}

// Each monitor's current wallpaper as a thumbnail at the monitor's real
// proportions, with the picture's name, folder and monitor written underneath,
// and a thin bar along the bottom counting down to the next change. Drag a
// thumbnail sideways to put the monitors in the order they sit on the desk.
// Hovering a thumbnail shows a delete button in its top-right corner.
internal sealed class NowShowingPanel : Control
{
    private const int ThumbHeight = 76, MinColumn = 180, Gap = 28, BarHeight = 3;
    private readonly List<NowShowingItem> items = [];
    private readonly List<Bitmap?> images = [];
    private readonly List<bool> failed = [];
    private readonly System.Windows.Forms.Timer clock = new() { Interval = 1000 };
    private readonly Font nameFont;
    private readonly ToolTip hint = new();
    private int dragIndex = -1, hoverIndex = -1, pressedDelete = -1;
    private bool dragging;
    private Point pressPoint;
    private float grabOffset, pointerX;
    private List<int> dragOrder = [];

    // Raised with the monitor IDs in their new left-to-right order after a drop.
    public event Action<IReadOnlyList<string>>? Rearranged;
    // Raised when a thumbnail's delete button is clicked.
    public event Action<NowShowingItem>? DeleteRequested;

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
        clock.Tick += (_, _) => Invalidate(CountdownBounds());
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var scale = SettingsAppearance.Scale(this);
        var lines = TextRenderer.MeasureText("Ag", nameFont).Height + 1 + 2 * TextRenderer.MeasureText("Ag", Font).Height;
        return new Size(proposedSize.Width, (int)Math.Ceiling((ThumbHeight + 8 + 12 + BarHeight) * scale) + lines);
    }

    private Rectangle CountdownBounds()
    {
        var height = (int)Math.Ceiling(BarHeight * SettingsAppearance.Scale(this)) + 2;
        return new(0, Height - height, Width, height);
    }

    public void UpdateClock() => clock.Enabled = Visible && FindForm()?.WindowState != FormWindowState.Minimized;

    protected override void OnVisibleChanged(EventArgs e) { UpdateClock(); base.OnVisibleChanged(e); }

    public bool HasImage(NowShowingItem item)
    {
        var index = items.IndexOf(item);
        return index >= 0 && images[index] != null;
    }

    public void SetItems(IEnumerable<NowShowingItem> shown)
    {
        EndDrag();
        var retained = items.Zip(images).ToDictionary(pair => pair.First, pair => pair.Second);
        items.Clear(); images.Clear(); failed.Clear();
        foreach (var item in shown)
        {
            retained.Remove(item, out var image);
            items.Add(item);
            images.Add(image);
            failed.Add(false);
        }
        foreach (var image in retained.Values) image?.Dispose();
        hoverIndex = pressedDelete = -1;
        AccessibleDescription = string.Join("; ", items.Select(item => $"{item.Monitor}: {System.IO.Path.GetFileName(item.Path)}"));
        hint.SetToolTip(this, items.Count > 1 ? "Drag the thumbnails to match how your monitors are arranged" : null);
        Invalidate();
    }

    private readonly record struct Slot(int Index, RectangleF Thumb, RectangleF Column);

    // Where each item sits when drawn in the given order. Every thumbnail uses
    // the same factor so the monitors keep their relative sizes.
    private List<Slot> Slots(IReadOnlyList<int> order)
    {
        var scale = SettingsAppearance.Scale(this);
        var tallest = Math.Max(1, items.Max(item => item.Resolution.Height));
        var k = ThumbHeight * scale / tallest;
        float Column(NowShowingItem item, float factor) => Math.Max(item.Resolution.Width * k * factor, MinColumn * scale * factor);
        var total = items.Sum(item => Column(item, 1)) + Gap * scale * (items.Count - 1);
        var fit = Math.Min(1f, Width / Math.Max(1f, total));
        var slots = new List<Slot>(order.Count);
        var x = 0f;
        foreach (var index in order)
        {
            var item = items[index];
            var column = Column(item, fit);
            slots.Add(new Slot(index, new RectangleF(x, 0, item.Resolution.Width * k * fit, item.Resolution.Height * k * fit),
                new RectangleF(x, 0, column, Height - (BarHeight + 4) * scale)));
            x += column + Gap * scale * fit;
        }
        return slots;
    }

    private List<int> Identity() => Enumerable.Range(0, items.Count).ToList();

    private int HitTest(Point point) =>
        items.Count < 2 ? -1 : ColumnAt(point);

    private int ColumnAt(Point point) =>
        items.Count == 0 ? -1 : Slots(Identity()).FirstOrDefault(slot => slot.Column.Contains(point), new Slot(-1, default, default)).Index;

    // The delete button sits inside the thumbnail's top-right corner.
    private RectangleF DeleteButton(RectangleF thumb)
    {
        var scale = SettingsAppearance.Scale(this);
        var size = Math.Min(24 * scale, Math.Min(thumb.Width, thumb.Height) - 8 * scale);
        return new RectangleF(thumb.Right - size - 4 * scale, thumb.Y + 4 * scale, size, size);
    }

    internal RectangleF DeleteButtonBounds(int index) => DeleteButton(Slots(Identity()).First(slot => slot.Index == index).Thumb);

    private int DeleteHitTest(Point point)
    {
        if (items.Count == 0 || dragging) return -1;
        foreach (var slot in Slots(Identity()))
            if (DeleteButton(slot.Thumb).Contains(point)) return slot.Index;
        return -1;
    }

    private void UpdateHover(Point point)
    {
        var index = ColumnAt(point);
        if (index == hoverIndex) return;
        hoverIndex = index;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        pressedDelete = DeleteHitTest(e.Location);
        if (pressedDelete >= 0) { Invalidate(); return; }
        dragIndex = HitTest(e.Location);
        if (dragIndex < 0) return;
        pressPoint = e.Location;
        grabOffset = e.X - Slots(Identity()).First(slot => slot.Index == dragIndex).Thumb.X;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragIndex >= 0 && !e.Button.HasFlag(MouseButtons.Left)) { EndDrag(); Invalidate(); }
        if (!dragging) UpdateHover(e.Location);
        if (dragIndex < 0)
        {
            var overDelete = DeleteHitTest(e.Location);
            Cursor = overDelete >= 0 || HitTest(e.Location) >= 0 ? Cursors.Hand : Cursors.Default;
            var tip = overDelete >= 0 ? "Delete this wallpaper file"
                : items.Count > 1 ? "Drag the thumbnails to match how your monitors are arranged" : null;
            if (hint.GetToolTip(this) != (tip ?? "")) hint.SetToolTip(this, tip);
            return;
        }
        if (!dragging)
        {
            var threshold = SystemInformation.DragSize;
            if (Math.Abs(e.X - pressPoint.X) < threshold.Width && Math.Abs(e.Y - pressPoint.Y) < threshold.Height) return;
            dragging = true;
            hint.Active = false;
            Cursor = Cursors.SizeWE;
        }
        pointerX = e.X;
        dragOrder = DropOrder();
        Invalidate();
    }

    // The order whose gap for the dragged thumbnail is nearest to where it is held.
    private List<int> DropOrder()
    {
        var others = Identity().Where(index => index != dragIndex).ToList();
        var width = Slots([dragIndex])[0].Thumb.Width;
        var centre = pointerX - grabOffset + width / 2;
        List<int>? best = null;
        var bestDistance = float.MaxValue;
        for (var position = 0; position <= others.Count; position++)
        {
            var candidate = new List<int>(others);
            candidate.Insert(position, dragIndex);
            var slot = Slots(candidate).First(s => s.Index == dragIndex).Thumb;
            var distance = Math.Abs(slot.X + slot.Width / 2 - centre);
            if (distance < bestDistance) { bestDistance = distance; best = candidate; }
        }
        return best!;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && pressedDelete >= 0)
        {
            var pressed = pressedDelete;
            pressedDelete = -1;
            Invalidate();
            if (DeleteHitTest(e.Location) == pressed) DeleteRequested?.Invoke(items[pressed]);
            return;
        }
        if (e.Button != MouseButtons.Left || dragIndex < 0) return;
        var order = dragging ? dragOrder : null;
        EndDrag();
        Cursor = HitTest(e.Location) >= 0 ? Cursors.Hand : Cursors.Default;
        if (order != null && !order.SequenceEqual(Identity())) Reorder(order);
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!dragging) { Cursor = Cursors.Default; UpdateHover(new Point(-1, -1)); }
    }

    private void EndDrag()
    {
        dragIndex = -1;
        dragging = false;
        dragOrder = [];
        hint.Active = true;
    }

    private void Reorder(IReadOnlyList<int> order)
    {
        var reorderedItems = order.Select(index => items[index]).ToList();
        var reorderedImages = order.Select(index => images[index]).ToList();
        var reorderedFailed = order.Select(index => failed[index]).ToList();
        items.Clear(); items.AddRange(reorderedItems);
        images.Clear(); images.AddRange(reorderedImages);
        failed.Clear(); failed.AddRange(reorderedFailed);
        AccessibleDescription = string.Join("; ", items.Select(item => $"{item.Monitor}: {System.IO.Path.GetFileName(item.Path)}"));
        Rearranged?.Invoke(items.Select(item => item.Id).ToArray());
    }

    // Looked up by item, since the user may have rearranged them while loading.
    public void SetImage(NowShowingItem item, Bitmap? image)
    {
        var index = items.FindIndex(shown => ReferenceEquals(shown, item));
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
        if (CountdownBounds().Contains(e.ClipRectangle))
        {
            DrawCountdown(g, scale);
            return;
        }
        var line = TextRenderer.MeasureText("Ag", Font).Height;
        var nameLine = TextRenderer.MeasureText("Ag", nameFont).Height;
        if (items.Count == 0)
        {
            TextRenderer.DrawText(g, "Your wallpapers appear here after the first change.", Font,
                new Rectangle(0, 0, Width, (int)(ThumbHeight * scale)), SettingsAppearance.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        else
        {
            Slot? floating = null;
            foreach (var slot in Slots(dragging ? dragOrder : Identity()))
            {
                if (dragging && slot.Index == dragIndex)
                {
                    // Leave a gap where the dragged monitor would land.
                    using var gapPath = SettingsAppearance.Rounded(slot.Thumb, 4 * scale);
                    using var gapPen = new Pen(SettingsAppearance.Accent, Math.Max(1, 1.5f * scale)) { DashStyle = DashStyle.Dash };
                    g.DrawPath(gapPen, gapPath);
                    floating = slot;
                    continue;
                }
                var item = items[slot.Index];
                var thumb = slot.Thumb;
                DrawThumbnail(g, thumb, images[slot.Index], failed[slot.Index], scale);
                if (!dragging && slot.Index == hoverIndex) DrawDeleteButton(g, DeleteButton(thumb), slot.Index == pressedDelete, scale);
                var textX = (int)thumb.X;
                var textY = (int)(thumb.Bottom + 8 * scale);
                var width = (int)slot.Column.Width;
                var name = System.IO.Path.GetFileNameWithoutExtension(item.Path);
                TextRenderer.DrawText(g, name, nameFont, new Rectangle(textX, textY, width, nameLine), SettingsAppearance.Ink,
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                textY += nameLine + 1;
                TextRenderer.DrawText(g, System.IO.Path.GetDirectoryName(item.Path) ?? "", Font, new Rectangle(textX, textY, width, line), SettingsAppearance.Muted,
                    TextFormatFlags.SingleLine | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix);
                textY += line;
                TextRenderer.DrawText(g, $"{item.Monitor}, {item.Resolution.Width:N0} × {item.Resolution.Height:N0}", Font,
                    new Rectangle(textX, textY, width, line), SettingsAppearance.Muted, TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            if (floating is { } held)
            {
                // The dragged thumbnail follows the pointer, kept inside the panel.
                var x = Math.Clamp(pointerX - grabOffset, 0, Math.Max(0, Width - held.Thumb.Width));
                var thumb = held.Thumb with { X = x };
                DrawThumbnail(g, thumb, images[held.Index], failed[held.Index], scale);
                using var outline = SettingsAppearance.Rounded(thumb, 4 * scale);
                using var pen = new Pen(SettingsAppearance.Accent, Math.Max(1, 2 * scale));
                g.DrawPath(pen, outline);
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

    // A dark rounded square with a white bin, readable over any wallpaper.
    private static void DrawDeleteButton(Graphics g, RectangleF bounds, bool pressed, float scale)
    {
        if (bounds.Width < 8) return;
        using (var path = SettingsAppearance.Rounded(bounds, 4 * scale))
        using (var fill = new SolidBrush(pressed ? Color.FromArgb(230, 196, 43, 28) : Color.FromArgb(190, 20, 20, 20)))
            g.FillPath(fill, path);
        var u = bounds.Width / 24f;
        float X(float v) => bounds.X + v * u;
        float Y(float v) => bounds.Y + v * u;
        using var pen = new Pen(Color.White, Math.Max(1, 1.5f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLine(pen, X(6), Y(7.5f), X(18), Y(7.5f));               // lid
        g.DrawLine(pen, X(10), Y(7.5f), X(10.5f), Y(5.5f));           // handle
        g.DrawLine(pen, X(10.5f), Y(5.5f), X(13.5f), Y(5.5f));
        g.DrawLine(pen, X(13.5f), Y(5.5f), X(14), Y(7.5f));
        g.DrawLines(pen, [new PointF(X(7.5f), Y(7.5f)), new PointF(X(8.5f), Y(18.5f)), new PointF(X(15.5f), Y(18.5f)), new PointF(X(16.5f), Y(7.5f))]); // bin
        g.DrawLine(pen, X(10.5f), Y(10.5f), X(10.75f), Y(16));       // ribs
        g.DrawLine(pen, X(13.5f), Y(10.5f), X(13.25f), Y(16));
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
            hint.Dispose();
            nameFont.Dispose();
            foreach (var image in images) image?.Dispose();
            images.Clear();
        }
        base.Dispose(disposing);
    }
}
