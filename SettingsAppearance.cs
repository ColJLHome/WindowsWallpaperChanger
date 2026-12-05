using System.Drawing.Drawing2D;

namespace WallpaperChanger;

// "Graphite" dark palette: charcoal surfaces, soft violet primary, teal highlights.
internal static class SettingsAppearance
{
    public static readonly Color Canvas = ColorTranslator.FromHtml("#1C1C20");
    public static readonly Color Surface = ColorTranslator.FromHtml("#24242A");
    public static readonly Color Sunken = ColorTranslator.FromHtml("#19191D");
    public static readonly Color Strip = ColorTranslator.FromHtml("#16161A");
    public static readonly Color Ink = ColorTranslator.FromHtml("#ECECEF");
    public static readonly Color Muted = ColorTranslator.FromHtml("#9A9AA6");
    public static readonly Color Border = ColorTranslator.FromHtml("#2E2E36");
    public static readonly Color ControlFill = ColorTranslator.FromHtml("#2A2A31");
    public static readonly Color ControlBorder = ColorTranslator.FromHtml("#3A3A44");
    public static readonly Color ControlHover = ColorTranslator.FromHtml("#34343C");
    public static readonly Color ControlPressed = ColorTranslator.FromHtml("#3D3D46");
    public static readonly Color Accent = ColorTranslator.FromHtml("#8B7CF6");
    public static readonly Color AccentHover = ColorTranslator.FromHtml("#9E91F8");
    public static readonly Color AccentPressed = ColorTranslator.FromHtml("#7A6AE8");
    public static readonly Color AccentInk = ColorTranslator.FromHtml("#140F2E");
    public static readonly Color AccentText = ColorTranslator.FromHtml("#B7AEFA");
    public static readonly Color Teal = ColorTranslator.FromHtml("#2BD4C4");
    public static readonly Color Good = ColorTranslator.FromHtml("#5FD49A");
    public static readonly Color Warn = ColorTranslator.FromHtml("#F2B35B");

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

    public static readonly Color Selection = ColorTranslator.FromHtml("#2D2A4A");
    public static readonly Color SelectionInk = ColorTranslator.FromHtml("#D7D2FF");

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
            var text = Rectangle.FromLTRB(e.Bounds.Left + 8, e.Bounds.Top, e.Bounds.Right - 4, e.Bounds.Bottom);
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
        using (var path = SettingsAppearance.Rounded(box, 4 * scale))
        {
            using var fill = new SolidBrush(check.Checked ? (hover ? SettingsAppearance.AccentHover : SettingsAppearance.Accent) : BoxFill);
            g.FillPath(fill, path);
            if (!check.Checked) { using var pen = new Pen(hover ? SettingsAppearance.AccentText : BoxBorder, 1.5f * scale); g.DrawPath(pen, path); }
        }
        if (check.Checked)
        {
            using var tick = new Pen(SettingsAppearance.AccentInk, 2f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(tick, [
                new PointF(box.X + box.Width * 0.24f, box.Y + box.Height * 0.52f),
                new PointF(box.X + box.Width * 0.43f, box.Y + box.Height * 0.70f),
                new PointF(box.X + box.Width * 0.77f, box.Y + box.Height * 0.32f)]);
        }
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
}

// Tabs drawn as a segmented pill strip above a rounded card.
internal sealed class ThemedTabControl : TabControl
{
    private int hotIndex = -1;

    public ThemedTabControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Padding = new Point(16, 7);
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
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var scale = SettingsAppearance.Scale(this);
        var card = RectangleF.Inflate(DisplayRectangle, 3 * scale, 3 * scale);
        using (var path = SettingsAppearance.Rounded(card, 10 * scale))
        using (var fill = new SolidBrush(SettingsAppearance.Surface))
        using (var pen = new Pen(SettingsAppearance.Border))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        if (TabCount == 0) return;
        var first = GetTabRect(0);
        var last = GetTabRect(TabCount - 1);
        var strip = RectangleF.FromLTRB(first.Left, first.Top, last.Right + 6 * scale, first.Bottom);
        strip.Inflate(0, -1 * scale);
        using (var path = SettingsAppearance.Rounded(strip, 9 * scale))
        using (var brush = new SolidBrush(SettingsAppearance.Strip))
            g.FillPath(brush, path);
        for (var i = 0; i < TabCount; i++)
        {
            var tab = GetTabRect(i);
            var pill = new RectangleF(tab.X + 3 * scale, tab.Y + 3 * scale, tab.Width - 2 * scale, tab.Height - 6 * scale);
            var selected = i == SelectedIndex;
            if (selected || i == hotIndex)
            {
                using var path = SettingsAppearance.Rounded(pill, 7 * scale);
                using var brush = new SolidBrush(selected ? SettingsAppearance.ControlHover : SettingsAppearance.ControlFill);
                g.FillPath(brush, path);
            }
            if (selected && Focused && ShowFocusCues)
            {
                using var path = SettingsAppearance.Rounded(RectangleF.Inflate(pill, -1.5f * scale, -1.5f * scale), 6 * scale);
                using var pen = new Pen(SettingsAppearance.AccentText, 1.5f * scale);
                g.DrawPath(pen, path);
            }
            using var font = selected ? new Font(Font, FontStyle.Bold) : null;
            TextRenderer.DrawText(g, TabPages[i].Text, font ?? Font, Rectangle.Round(pill), selected ? Color.White : SettingsAppearance.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }
}

// A small illustration of two screens sharing a horizon, painted at the current DPI.
internal sealed class LandscapeIllustration : Control
{
    public LandscapeIllustration()
    {
        DoubleBuffered = true;
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
        AccessibleName = "Landscape across two screens";
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var scale = Math.Min(Width / 260f, Height / 100f);
        g.TranslateTransform((Width - 260 * scale) / 2, (Height - 100 * scale) / 2);
        g.ScaleTransform(scale, scale);
        using var sky = new LinearGradientBrush(new Rectangle(0, 0, 260, 100), ColorTranslator.FromHtml("#3B2F7A"), ColorTranslator.FromHtml("#8B7CF6"), 20f);
        using var far = new SolidBrush(ColorTranslator.FromHtml("#5A4FB0"));
        using var near = new SolidBrush(ColorTranslator.FromHtml("#1FA89B"));
        using var sun = new SolidBrush(ColorTranslator.FromHtml("#F6C98A"));
        using var bezel = new SolidBrush(SettingsAppearance.Surface);
        using var frame = new Pen(SettingsAppearance.ControlBorder, 1);
        foreach (var screen in new[] { new Rectangle(4, 13, 141, 79), new Rectangle(156, 0, 100, 79) })
        {
            using (var outline = SettingsAppearance.Rounded(screen, 6))
            {
                g.FillPath(bezel, outline);
                g.DrawPath(frame, outline);
            }
            var state = g.Save();
            var picture = Rectangle.Inflate(screen, -5, -5);
            using (var clip = SettingsAppearance.Rounded(picture, 3)) g.SetClip(clip);
            g.FillRectangle(sky, picture);
            g.FillEllipse(sun, 178, 14, 23, 23);
            g.FillPolygon(far, [new(0, 85), new(64, 28), new(112, 67), new(177, 38), new(260, 79), new(260, 100), new(0, 100)]);
            g.FillPolygon(near, [new(0, 79), new(47, 61), new(103, 84), new(154, 58), new(213, 70), new(260, 53), new(260, 100), new(0, 100)]);
            g.Restore(state);
        }
    }
}
