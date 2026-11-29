using System.Drawing.Drawing2D;

namespace WallpaperChanger;

internal static class SettingsAppearance
{
    public static readonly Color Canvas = ColorTranslator.FromHtml("#EDF2F4");
    public static readonly Color Ink = ColorTranslator.FromHtml("#18313D");
    public static readonly Color Muted = ColorTranslator.FromHtml("#5F727C");
    public static readonly Color Accent = ColorTranslator.FromHtml("#235B75");
    public static readonly Color Border = ColorTranslator.FromHtml("#CFDADF");

    public static Label Heading(string text, float size = 15) => new()
    {
        Text = text, AutoSize = true, ForeColor = Ink,
        Font = new Font("Bahnschrift", size), Margin = new Padding(0, 0, 0, 8)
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
        using var sky = new SolidBrush(Color.FromArgb(208, 227, 234));
        using var far = new SolidBrush(Color.FromArgb(144, 180, 184));
        using var near = new SolidBrush(SettingsAppearance.Accent);
        using var sun = new SolidBrush(Color.FromArgb(249, 221, 151));
        using var frame = new Pen(SettingsAppearance.Border, 1);
        foreach (var screen in new[] { new Rectangle(4, 13, 141, 79), new Rectangle(156, 0, 100, 79) })
        {
            g.FillRectangle(Brushes.White, screen);
            g.DrawRectangle(frame, screen);
            var state = g.Save();
            var picture = Rectangle.Inflate(screen, -6, -6);
            g.SetClip(picture);
            g.FillRectangle(sky, picture);
            g.FillEllipse(sun, 178, 14, 23, 23);
            g.FillPolygon(far, [new(0, 85), new(64, 28), new(112, 67), new(177, 38), new(260, 79), new(260, 100), new(0, 100)]);
            g.FillPolygon(near, [new(0, 79), new(47, 61), new(103, 84), new(154, 58), new(213, 70), new(260, 53), new(260, 100), new(0, 100)]);
            g.Restore(state);
        }
    }
}
