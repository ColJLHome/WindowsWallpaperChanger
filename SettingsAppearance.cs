using System.Drawing.Drawing2D;

namespace WallpaperChanger;

// "Graphite, tinted": blue-grey charcoal surfaces. The accent is taken from the
// wallpaper currently on screen, so the window matches the desktop.
internal static class SettingsAppearance
{
    public static readonly Color Canvas = ColorTranslator.FromHtml("#17181B");
    public static readonly Color Surface = ColorTranslator.FromHtml("#202226");
    public static readonly Color Sunken = Surface; // lists sit raised on the canvas
    public static readonly Color Strip = ColorTranslator.FromHtml("#1B1C20");
    public static readonly Color Ink = ColorTranslator.FromHtml("#E8E6E3");
    public static readonly Color Muted = ColorTranslator.FromHtml("#8E9097");
    public static readonly Color Border = ColorTranslator.FromHtml("#2C2F35");
    public static readonly Color ControlFill = ColorTranslator.FromHtml("#2A2D33");
    public static readonly Color ControlBorder = ColorTranslator.FromHtml("#2A2D33");
    public static readonly Color ControlHover = ColorTranslator.FromHtml("#33363D");
    public static readonly Color ControlPressed = ColorTranslator.FromHtml("#3A3E46");
    public static readonly Color Good = ColorTranslator.FromHtml("#9FCFA6");
    public static readonly Color Warn = ColorTranslator.FromHtml("#E4B26A");
    public static readonly Color DefaultTint = ColorTranslator.FromHtml("#6FB3C8");

    public static Color Accent { get; private set; }
    public static Color AccentHover { get; private set; }
    public static Color AccentPressed { get; private set; }
    public static Color AccentInk { get; private set; }
    public static Color AccentText { get; private set; }
    public static Color Selection { get; private set; }
    public static Color SelectionInk { get; private set; }

    static SettingsAppearance() { SetTint(DefaultTint); DefaultTintAccent = Accent; }

    public static readonly Color DefaultTintAccent;

    // Keeps the source hue but fixes saturation and lightness, so any wallpaper
    // gives an accent that reads well on the dark surfaces with dark text on it.
    public static void SetTint(Color source)
    {
        var hue = source.GetHue();
        var saturation = source.GetSaturation();
        if (saturation < 0.12f) { hue = DefaultTint.GetHue(); saturation = DefaultTint.GetSaturation(); }
        saturation = Math.Clamp(saturation, 0.32f, 0.6f);
        Accent = FromHsl(hue, saturation, 0.62f);
        AccentHover = FromHsl(hue, saturation, 0.69f);
        AccentPressed = FromHsl(hue, saturation, 0.55f);
        AccentInk = FromHsl(hue, 0.5f, 0.1f);
        AccentText = FromHsl(hue, saturation, 0.75f);
        Selection = FromHsl(hue, 0.2f, 0.19f);
        SelectionInk = FromHsl(hue, 0.45f, 0.88f);
    }

    // The most prominent saturated colour in an image: pixels are grouped by
    // hue, weighted by how colourful they are, and the heaviest group averaged.
    public static Color DominantColour(Image image)
    {
        using var small = new Bitmap(48, 27);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(image, new Rectangle(0, 0, small.Width, small.Height));
        }
        var weight = new double[24];
        var r = new double[24]; var gr = new double[24]; var b = new double[24];
        for (var y = 0; y < small.Height; y++)
            for (var x = 0; x < small.Width; x++)
            {
                var c = small.GetPixel(x, y);
                var light = c.GetBrightness();
                if (light < 0.12f || light > 0.92f) continue;
                var w = c.GetSaturation() * (1 - Math.Abs(light - 0.5f));
                var bin = (int)(c.GetHue() / 15) % 24;
                weight[bin] += w; r[bin] += c.R * w; gr[bin] += c.G * w; b[bin] += c.B * w;
            }
        var best = Array.IndexOf(weight, weight.Max());
        return weight[best] <= 0.5 ? DefaultTint
            : Color.FromArgb((int)(r[best] / weight[best]), (int)(gr[best] / weight[best]), (int)(b[best] / weight[best]));
    }

    private static Color FromHsl(float hue, float saturation, float lightness)
    {
        var chroma = (1 - Math.Abs(2 * lightness - 1)) * saturation;
        var h = hue / 60f;
        var x = chroma * (1 - Math.Abs(h % 2 - 1));
        var (r, g, b) = h switch
        {
            < 1 => (chroma, x, 0f), < 2 => (x, chroma, 0f), < 3 => (0f, chroma, x),
            < 4 => (0f, x, chroma), < 5 => (x, 0f, chroma), _ => (chroma, 0f, x)
        };
        var m = lightness - chroma / 2;
        return Color.FromArgb((int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
    }

    public static Label Heading(string text, float size = 15) => new()
    {
        Text = text, AutoSize = true, ForeColor = Ink,
        Font = new Font("Segoe UI Semibold", size), Margin = new Padding(0, 0, 0, 8)
    };

    public static Label Copy(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = Muted,
        Dock = DockStyle.Top, MaximumSize = new Size(300, 0), Margin = new Padding(0, 0, 0, 12)
    };

    public static FlowLayoutPanel Flow() => new()
    {
        Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Margin = Padding.Empty, Padding = Padding.Empty
    };

    public static TableLayoutPanel Stack() => new()
    {
        Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        ColumnCount = 1, Margin = Padding.Empty, Padding = Padding.Empty
    };

    public static void AddRow(TableLayoutPanel table, Control control, SizeType type = SizeType.AutoSize, float height = 0)
    {
        var row = table.RowStyles.Count;
        table.RowCount = row + 1;
        table.RowStyles.Add(new RowStyle(type, height));
        table.Controls.Add(control, 0, row);
    }

    public static Button Button(string text, Action click, bool primary = false)
    {
        var button = new ThemedButton(primary)
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(0, 38), Padding = new Padding(12, 6, 12, 6),
            Margin = new Padding(0, 0, 8, 8), Cursor = Cursors.Hand
        };
        button.Click += (_, _) => click();
        return button;
    }

    // Colours the standard input controls; call once a form's controls exist.
    public static void Apply(Control root)
    {
        foreach (Control control in root.Controls)
        {
            switch (control)
            {
                case TextBox or NumericUpDown or ComboBox or ListBox:
                    control.BackColor = ControlFill;
                    control.ForeColor = Ink;
                    if (control is TextBox text) text.BorderStyle = BorderStyle.FixedSingle;
                    if (control is NumericUpDown number) number.BorderStyle = BorderStyle.FixedSingle;
                    if (control is ListBox list) StyleList(list);
                    break;
                case ListView view:
                    StyleList(view);
                    break;
                case CheckBox check:
                    check.FlatStyle = FlatStyle.Flat;
                    check.ForeColor = Ink;
                    check.Paint += (_, e) => ThemedCheckBox.PaintCheck(check, e.Graphics);
                    check.MouseEnter += (_, _) => check.Invalidate();
                    check.MouseLeave += (_, _) => check.Invalidate();
                    check.Padding = new Padding(8, 0, 0, 0); // room for the larger box
                    break;
            }
            Apply(control);
        }
    }


    private static void StyleList(ListBox list)
    {
        if (list.DrawMode != DrawMode.Normal) return;
        list.BorderStyle = BorderStyle.None;
        list.BackColor = Sunken;
        list.DrawMode = DrawMode.OwnerDrawFixed;
        list.ItemHeight = (int)Math.Ceiling(list.Font.GetHeight() * 1.7);
        list.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var selected = (e.State & DrawItemState.Selected) != 0;
            using (var back = new SolidBrush(selected ? Selection : Sunken)) e.Graphics.FillRectangle(back, e.Bounds);
            if (selected) { using var bar = new SolidBrush(Accent); e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 4, 3, e.Bounds.Height - 8); }
            var text = Rectangle.FromLTRB(e.Bounds.Left + 10, e.Bounds.Top, e.Bounds.Right - 6, e.Bounds.Bottom);
            TextRenderer.DrawText(e.Graphics, list.GetItemText(list.Items[e.Index]), list.Font, text, selected ? SelectionInk : Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
    }

    private static void StyleList(ListView view)
    {
        if (view.OwnerDraw || view.View != View.Details) return;
        view.OwnerDraw = true;
        view.BackColor = Sunken;
        view.DrawColumnHeader += (_, e) =>
        {
            using (var back = new SolidBrush(Strip)) e.Graphics.FillRectangle(back, e.Bounds);
            using (var line = new Pen(Border)) e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            using var font = new Font(view.Font.FontFamily, view.Font.Size * 0.9f, FontStyle.Bold);
            var text = Rectangle.FromLTRB(e.Bounds.Left + 8, e.Bounds.Top, e.Bounds.Right - 4, e.Bounds.Bottom);
            TextRenderer.DrawText(e.Graphics, e.Header?.Text, font, text, Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
        view.DrawItem += (_, e) => e.DrawDefault = false;
        view.DrawSubItem += (_, e) =>
        {
            if (e.Item is null || e.SubItem is null) return;
            var selected = e.Item.Selected;
            using (var back = new SolidBrush(selected ? Selection : Sunken)) e.Graphics.FillRectangle(back, e.Bounds);
            if (selected && e.ColumnIndex == 0) { using var bar = new SolidBrush(Accent); e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 3, 3, e.Bounds.Height - 6); }
            var colour = e.Item.ForeColor == view.ForeColor || e.Item.ForeColor == Ink ? (selected ? SelectionInk : Ink) : e.Item.ForeColor;
            var textLeft = e.Bounds.Left + 8;
            if (view.CheckBoxes && e.ColumnIndex == 0)
            {
                // Draw over the native state-icon area so clicks and Space still toggle the item.
                var scale = Scale(view);
                var state = view.GetItemRect(e.ItemIndex, ItemBoundsPortion.Icon);
                var size = 16 * scale;
                var box = new RectangleF(e.Bounds.Left + 4 * scale, e.Bounds.Top + (e.Bounds.Height - size) / 2, size, size);
                ThemedCheckBox.PaintBox(e.Graphics, box, e.Item.Checked, false, scale);
                textLeft = (int)Math.Max(box.Right + 8 * scale, state.Right + 2);
            }
            var text = Rectangle.FromLTRB(textLeft, e.Bounds.Top, e.Bounds.Right - 4, e.Bounds.Bottom);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, view.Font, text, colour,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
        // Selection changes only repaint the focused row by default; repaint all so the highlight never goes stale.
        view.SelectedIndexChanged += (_, _) => view.Invalidate();
    }

    public static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (d <= 0) { path.AddRectangle(bounds); return path; }
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Color EffectiveBackColor(Control? control)
    {
        for (; control != null; control = control.Parent)
            if (control.BackColor.A == 255) return control.BackColor;
        return Canvas;
    }

    public static float Scale(Control control) => control.DeviceDpi / 96f;
}

// A rounded, owner-drawn button. Still a Button, so AcceptButton, DialogResult and PerformClick behave normally.
internal sealed class ThemedButton : Button
{
    private readonly bool primary;
    private bool hover, pressed;

    public ThemedButton(bool primary)
    {
        this.primary = primary;
        FlatStyle = FlatStyle.Flat; // keeps preferred-size measurement flat-style
        UseVisualStyleBackColor = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(SettingsAppearance.EffectiveBackColor(Parent));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var scale = SettingsAppearance.Scale(this);
        Color fill, border, ink;
        if (!Enabled)
        {
            fill = primary ? Color.FromArgb(70, SettingsAppearance.Accent) : SettingsAppearance.Surface;
            border = primary ? Color.Transparent : SettingsAppearance.Border;
            ink = Color.FromArgb(110, SettingsAppearance.Ink);
        }
        else if (primary)
        {
            fill = pressed ? SettingsAppearance.AccentPressed : hover ? SettingsAppearance.AccentHover : SettingsAppearance.Accent;
            border = fill;
            ink = SettingsAppearance.AccentInk;
        }
        else
        {
            fill = pressed ? SettingsAppearance.ControlPressed : hover ? SettingsAppearance.ControlHover : SettingsAppearance.ControlFill;
            border = SettingsAppearance.ControlBorder;
            ink = SettingsAppearance.Ink;
        }
        var bounds = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = SettingsAppearance.Rounded(bounds, 7 * scale))
        {
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, path);
            if (border.A > 0) { using var pen = new Pen(border); g.DrawPath(pen, path); }
        }
        if (Focused && ShowFocusCues && Enabled)
        {
            var ring = RectangleF.Inflate(bounds, -2 * scale, -2 * scale);
            using var path = SettingsAppearance.Rounded(ring, 5 * scale);
            using var pen = new Pen(primary ? Color.FromArgb(160, SettingsAppearance.AccentInk) : SettingsAppearance.AccentText, 1.5f * scale);
            g.DrawPath(pen, path);
        }
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
}

// Repaints a checkbox with a dark, high-contrast box and a violet checked state.
internal static class ThemedCheckBox
{
    public static readonly Color BoxFill = ColorTranslator.FromHtml("#0E0E11");
    public static readonly Color BoxBorder = ColorTranslator.FromHtml("#6A6A78");

    public static void PaintCheck(CheckBox check, Graphics g)
    {
        var scale = SettingsAppearance.Scale(check);
        g.Clear(SettingsAppearance.EffectiveBackColor(check.Parent));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var size = 16 * scale;
        var box = new RectangleF(1 * scale, (check.Height - size) / 2, size, size);
        var hover = check.Enabled && check.ClientRectangle.Contains(check.PointToClient(Cursor.Position));
        PaintBox(g, box, check.Checked, hover, scale);
        if (check.Focused)
        {
            using var path = SettingsAppearance.Rounded(RectangleF.Inflate(box, 2.5f * scale, 2.5f * scale), 6 * scale);
            using var pen = new Pen(SettingsAppearance.AccentText, 1.2f * scale);
            g.DrawPath(pen, path);
        }
        var text = Rectangle.FromLTRB((int)(box.Right + 7 * scale), 0, check.Width, check.Height);
        TextRenderer.DrawText(g, check.Text, check.Font, text, check.Enabled ? SettingsAppearance.Ink : SettingsAppearance.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }

    public static void PaintBox(Graphics g, RectangleF box, bool isChecked, bool hover, float scale)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = SettingsAppearance.Rounded(box, 4 * scale))
        {
            using var fill = new SolidBrush(isChecked ? (hover ? SettingsAppearance.AccentHover : SettingsAppearance.Accent) : BoxFill);
            g.FillPath(fill, path);
            if (!isChecked) { using var pen = new Pen(hover ? SettingsAppearance.AccentText : BoxBorder, 1.5f * scale); g.DrawPath(pen, path); }
        }
        if (isChecked)
        {
            using var tick = new Pen(SettingsAppearance.AccentInk, 2f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(tick, [
                new PointF(box.X + box.Width * 0.24f, box.Y + box.Height * 0.52f),
                new PointF(box.X + box.Width * 0.43f, box.Y + box.Height * 0.70f),
                new PointF(box.X + box.Width * 0.77f, box.Y + box.Height * 0.32f)]);
        }
        g.SmoothingMode = smoothing;
    }
}

// Plain text tabs over a hairline, with the selected tab underlined in the accent.
internal sealed class ThemedTabControl : TabControl
{
    private int hotIndex = -1;

    public ThemedTabControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Padding = new Point(12, 8);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var index = Enumerable.Range(0, TabCount).FirstOrDefault(i => GetTabRect(i).Contains(e.Location), -1);
        if (index != hotIndex) { hotIndex = index; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { hotIndex = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(SettingsAppearance.EffectiveBackColor(Parent));
        if (TabCount == 0) return;
        var scale = SettingsAppearance.Scale(this);
        var bottom = GetTabRect(0).Bottom;
        using (var line = new Pen(SettingsAppearance.Border)) g.DrawLine(line, 0, bottom - 1, Width, bottom - 1);
        for (var i = 0; i < TabCount; i++)
        {
            var tab = GetTabRect(i);
            var selected = i == SelectedIndex;
            var text = Rectangle.FromLTRB(tab.Left, tab.Top, tab.Right, bottom - (int)(2 * scale));
            if (selected)
            {
                using var brush = new SolidBrush(SettingsAppearance.Accent);
                var inset = (int)(8 * scale);
                g.FillRectangle(brush, tab.Left + inset, bottom - 2 * scale, tab.Width - 2 * inset, 2 * scale);
            }
            if (selected && Focused && ShowFocusCues)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = SettingsAppearance.Rounded(RectangleF.Inflate(text, -3 * scale, -4 * scale), 4 * scale);
                using var pen = new Pen(SettingsAppearance.ControlPressed, 1.5f * scale);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, TabPages[i].Text, Font, text,
                selected ? SettingsAppearance.Ink : i == hotIndex ? SettingsAppearance.AccentText : SettingsAppearance.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }
}
