using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;

namespace WallpaperChanger;

// An Explorer-style folder tree for choosing a wallpaper location. Folders load in the
// background when expanded, so a slow or offline network share never freezes the window.
// The address box shows the selected folder and also accepts a typed path or UNC share.
internal static class FolderPickerDialog
{
    private enum Glyph { Folder, Drive, NetworkDrive, Network, Computer, Star, None }

    // Tag of every real node. Path is null for groups such as "This PC".
    private sealed record Entry(string? Path, Glyph Glyph, Func<List<(string Text, string Path, Glyph Glyph)>> Children);

    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(15);
    private const string PlaceholderText = "Loading…";

    public static Form Create(Font font, IEnumerable<string> existingFolders)
    {
        var dialog = new Form
        {
            Text = "Add folder location", ClientSize = new Size(680, 600), MinimumSize = new Size(520, 460),
            StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
            Font = font, BackColor = SettingsAppearance.Canvas, ForeColor = SettingsAppearance.Ink, AutoScaleMode = AutoScaleMode.Dpi
        };
        var content = SettingsAppearance.Stack();
        content.AutoSize = false;
        content.Padding = new Padding(24);
        dialog.Controls.Add(content);
        SettingsAppearance.AddRow(content, SettingsAppearance.Heading("Add a folder location", 18));
        var hint = SettingsAppearance.Copy(@"Pick a folder, or type a path such as \\server\photos and press Enter.");
        hint.MaximumSize = new Size(460, 0);
        SettingsAppearance.AddRow(content, hint);

        var address = new TextBox { Name = "FolderPath", Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 10), AccessibleName = "Selected folder path" };
        SettingsAppearance.AddRow(content, address);

        var tree = new FolderTreeView
        {
            Name = "FolderTree", Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HideSelection = false, ShowLines = false,
            ShowRootLines = true, FullRowSelect = true, HotTracking = true, DrawMode = TreeViewDrawMode.OwnerDrawText,
            BackColor = SettingsAppearance.Sunken, ForeColor = SettingsAppearance.Ink, AccessibleName = "Folders",
            ItemHeight = (int)Math.Ceiling(font.GetHeight() * 1.65)
        };
        var surface = new Panel { Dock = DockStyle.Fill, BackColor = SettingsAppearance.Sunken, Padding = new Padding(1, 6, 1, 6), Margin = new Padding(0, 0, 0, 18) };
        surface.Paint += (_, e) => { using var pen = new Pen(SettingsAppearance.Border); e.Graphics.DrawRectangle(pen, 0, 0, surface.Width - 1, surface.Height - 1); };
        surface.Controls.Add(tree);
        SettingsAppearance.AddRow(content, surface, SizeType.Percent, 100);

        var actions = SettingsAppearance.Flow();
        actions.FlowDirection = FlowDirection.RightToLeft;
        var add = SettingsAppearance.Button("Add folder", () => { }, true);
        add.Name = "AddFolder";
        add.DialogResult = DialogResult.OK;
        var cancel = SettingsAppearance.Button("Cancel", () => { });
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.Add(add);
        actions.Controls.Add(cancel);
        SettingsAppearance.AddRow(content, actions);
        dialog.CancelButton = cancel;

        var updatingAddress = false;
        void UpdateAdd() => add.Enabled = address.Text.Trim().Length > 0;
        address.TextChanged += (_, _) => UpdateAdd();
        UpdateAdd();

        tree.DrawNode += (_, e) => DrawNode(tree, e);
        tree.HandleCreated += (_, _) => tree.ImageList = CreateGlyphs(SettingsAppearance.Scale(tree));
        tree.BeforeExpand += (_, e) => { if (e.Node != null) _ = LoadChildrenAsync(tree, e.Node); };
        tree.AfterSelect += (_, e) =>
        {
            if (e.Node?.Tag is not Entry { Path: { } path }) return;
            updatingAddress = true;
            address.Text = path;
            updatingAddress = false;
        };
        // Typing deselects so the box, not a stale tree selection, decides what is added.
        address.TextChanged += (_, _) => { if (!updatingAddress) tree.SelectedNode = null; };
        address.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await RevealAsync(tree, address.Text);
        };
        tree.NodeMouseDoubleClick += (_, e) =>
        {
            // Double-clicking a folder with nothing beneath it adds it, like a file dialog.
            if (e.Node?.Tag is Entry { Path: not null } && e.Node.Nodes.Count == 0) add.PerformClick();
        };

        AddRoots(tree, existingFolders);
        dialog.Shown += (_, _) =>
        {
            var thisPc = tree.Nodes.Cast<TreeNode>().FirstOrDefault(node => node.Name == "ThisPC");
            thisPc?.Expand();
            tree.Focus();
        };
        SettingsAppearance.Apply(dialog);
        return dialog;
    }

    public static Task RevealAsync(Form dialog, string path) => RevealAsync((TreeView)dialog.Controls.Find("FolderTree", true).Single(), path);

    public static string SelectedPath(Form dialog) => ((TextBox)dialog.Controls.Find("FolderPath", true).Single()).Text;

    private static void AddRoots(TreeView tree, IEnumerable<string> existingFolders)
    {
        var quick = new (Environment.SpecialFolder Folder, string Name)[]
        {
            (Environment.SpecialFolder.MyPictures, "Pictures"),
            (Environment.SpecialFolder.Desktop, "Desktop"),
            (Environment.SpecialFolder.UserProfile, Environment.UserName)
        };
        foreach (var (special, name) in quick)
        {
            var path = Environment.GetFolderPath(special);
            if (path.Length > 0) tree.Nodes.Add(CreateNode(name, path, Glyph.Star));
        }
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        if (!string.IsNullOrEmpty(oneDrive)) tree.Nodes.Add(CreateNode("OneDrive", oneDrive, Glyph.Folder));

        var thisPc = CreateGroup("This PC", Glyph.Computer, ListDrives);
        thisPc.Name = "ThisPC";
        tree.Nodes.Add(thisPc);

        // Windows cannot list a server's shares through the folder APIs, so offer the
        // shares already in use and let the address box reach any others.
        var shares = existingFolders.Where(path => path.StartsWith(@"\\", StringComparison.Ordinal))
            .Select(ShareRoot).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var network = CreateGroup("Network", Glyph.Network, () => shares.Select(share => (share, share, Glyph.NetworkDrive)).ToList());
        network.Name = "Network";
        tree.Nodes.Add(network);
    }

    private static List<(string, string, Glyph)> ListDrives()
    {
        var drives = new List<(string, string, Glyph)>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            var letter = drive.Name.TrimEnd('\\');
            var network = drive.DriveType == DriveType.Network;
            string label;
            try { label = !network && drive.IsReady && drive.VolumeLabel.Length > 0 ? drive.VolumeLabel : network ? "Network drive" : drive.DriveType == DriveType.Removable ? "Removable drive" : "Local Disk"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { label = network ? "Network drive" : "Drive"; }
            drives.Add(($"{label} ({letter})", drive.Name, network ? Glyph.NetworkDrive : Glyph.Drive));
        }
        return drives;
    }

    private static List<(string, string, Glyph)> ListFolders(string path)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, RecurseSubdirectories = false };
        return Directory.EnumerateDirectories(path, "*", options)
            .Select(folder => (Path.GetFileName(folder), folder, Glyph.Folder))
            .OrderBy(folder => folder.Item1, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static TreeNode CreateNode(string text, string path, Glyph glyph) =>
        WithPlaceholder(new TreeNode(text) { Tag = new Entry(path, glyph, () => ListFolders(path)), ImageIndex = (int)glyph, SelectedImageIndex = (int)glyph, ToolTipText = path });

    private static TreeNode CreateGroup(string text, Glyph glyph, Func<List<(string, string, Glyph)>> children) =>
        WithPlaceholder(new TreeNode(text) { Tag = new Entry(null, glyph, children), ImageIndex = (int)glyph, SelectedImageIndex = (int)glyph });

    private static TreeNode WithPlaceholder(TreeNode node)
    {
        node.Nodes.Add(new TreeNode(PlaceholderText) { ImageIndex = (int)Glyph.None, SelectedImageIndex = (int)Glyph.None });
        return node;
    }

    private static bool IsUnloaded(TreeNode node) => node.Nodes.Count == 1 && node.Nodes[0].Tag == null && node.Nodes[0].Text == PlaceholderText;

    private static readonly Dictionary<TreeNode, Task> loading = [];

    private static Task LoadChildrenAsync(TreeView tree, TreeNode node)
    {
        if (!IsUnloaded(node) || node.Tag is not Entry entry) return Task.CompletedTask;
        if (loading.TryGetValue(node, out var running)) return running;
        var task = LoadAsync();
        loading[node] = task;
        return task;

        async Task LoadAsync()
        {
            List<(string Text, string Path, Glyph Glyph)>? children = null;
            string? problem = null;
            try
            {
                var work = Task.Run(entry.Children);
                if (await Task.WhenAny(work, Task.Delay(LoadTimeout)) != work) problem = "Not responding";
                else children = await work;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
            { problem = ex is UnauthorizedAccessException ? "Access denied" : "Can't open — " + ex.Message; }
            finally { loading.Remove(node); }
            if (tree.IsDisposed) return;
            // Normally this resumes on the UI thread; marshal back in case no WinForms context was installed.
            if (tree.InvokeRequired) tree.Invoke(Show); else Show();

            void Show()
            {
                if (node.TreeView == null) return;
                tree.BeginUpdate();
                try
                {
                    node.Nodes.Clear();
                    if (problem != null) node.Nodes.Add(new TreeNode(problem) { ImageIndex = (int)Glyph.None, SelectedImageIndex = (int)Glyph.None, ForeColor = SettingsAppearance.Warn });
                    else if (children!.Count == 0 && entry.Path == null) node.Nodes.Add(new TreeNode(node.Name == "Network" ? @"Type a share such as \\server\photos above" : "Nothing here") { ImageIndex = (int)Glyph.None, SelectedImageIndex = (int)Glyph.None });
                    else foreach (var child in children!) node.Nodes.Add(CreateNode(child.Text, child.Path, child.Glyph));
                }
                finally { tree.EndUpdate(); }
                if (node.Nodes.Count > 0) node.Expand();
            }
        }
    }

    // Expand the tree down to a typed path, adding a network share root when needed.
    internal static async Task RevealAsync(TreeView tree, string typed)
    {
        string path;
        try
        {
            path = typed.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path)) return;
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }

        var container = tree.Nodes.Cast<TreeNode>().First(node => node.Name == (path.StartsWith(@"\\", StringComparison.Ordinal) ? "Network" : "ThisPC"));
        await LoadChildrenAsync(tree, container);
        await new UiThread(tree);
        container.Expand();
        var current = container.Nodes.Cast<TreeNode>().Where(node => node.Tag is Entry { Path: { } p } && IsWithin(path, p))
            .OrderByDescending(node => ((Entry)node.Tag!).Path!.Length).FirstOrDefault();
        if (current == null && ShareRoot(path) is { } share)
        {
            if (container.Nodes.Count == 1 && container.Nodes[0].Tag == null) container.Nodes.Clear();
            current = CreateNode(share, share, Glyph.NetworkDrive);
            container.Nodes.Add(current);
        }
        while (current != null)
        {
            tree.SelectedNode = current;
            current.EnsureVisible();
            var currentPath = ((Entry)current.Tag!).Path!;
            if (string.Equals(Path.TrimEndingDirectorySeparator(currentPath), path, StringComparison.OrdinalIgnoreCase)) break;
            await LoadChildrenAsync(tree, current);
            await new UiThread(tree);
            current.Expand();
            var parent = current;
            current = parent.Nodes.Cast<TreeNode>().FirstOrDefault(node => node.Tag is Entry { Path: { } p } && IsWithin(path, p));
            if (current == null)
            {
                // Hidden folders are not listed, but a typed path may pass through one.
                var name = path[WithSeparator(currentPath).Length..].Split(Path.DirectorySeparatorChar)[0];
                if (parent.Nodes.Count == 1 && parent.Nodes[0].Tag == null) parent.Nodes.Clear();
                current = CreateNode(name, Path.Combine(currentPath, name), Glyph.Folder);
                parent.Nodes.Add(current);
                parent.Expand();
            }
        }
        tree.Focus();
    }

    private static bool IsWithin(string path, string folder)
    {
        return string.Equals(path, Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(WithSeparator(folder), StringComparison.OrdinalIgnoreCase);
    }

    // Drive roots such as C:\ keep their separator when trimmed, so add one only when missing.
    private static string WithSeparator(string folder) => Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;

    private static string? ShareRoot(string path)
    {
        var parts = path.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $@"\\{parts[0]}\{parts[1]}" : null;
    }

    private static void DrawNode(TreeView tree, DrawTreeNodeEventArgs e)
    {
        if (e.Node == null || e.Bounds.IsEmpty) return;
        var selected = (e.State & TreeNodeStates.Selected) != 0;
        var hot = (e.State & TreeNodeStates.Hot) != 0;
        var row = new Rectangle(e.Bounds.Left - 2, e.Bounds.Top, tree.ClientSize.Width - e.Bounds.Left + 2, e.Bounds.Height);
        var back = selected ? SettingsAppearance.Selection : hot && e.Node.Tag is Entry ? SettingsAppearance.ControlHover : SettingsAppearance.Sunken;
        using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, row);
        var colour = e.Node.Tag is not Entry ? (e.Node.ForeColor.IsEmpty ? SettingsAppearance.Muted : e.Node.ForeColor)
            : selected ? SettingsAppearance.SelectionInk : SettingsAppearance.Ink;
        var font = e.Node.Tag is Entry { Path: null } ? new Font(tree.Font, FontStyle.Bold) : tree.Font;
        TextRenderer.DrawText(e.Graphics, e.Node.Text, font, Rectangle.FromLTRB(e.Bounds.Left + 2, e.Bounds.Top, row.Right - 6, e.Bounds.Bottom), colour,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (!ReferenceEquals(font, tree.Font)) font.Dispose();
    }

    private static ImageList CreateGlyphs(float scale)
    {
        var size = (int)Math.Round(18 * scale);
        var images = new ImageList { ImageSize = new Size(size, size), ColorDepth = ColorDepth.Depth32Bit };
        foreach (Glyph glyph in Enum.GetValues<Glyph>()) images.Images.Add(DrawGlyph(glyph, size, scale));
        return images;
    }

    private static Bitmap DrawGlyph(Glyph glyph, int size, float scale)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var folderFill = ColorTranslator.FromHtml("#D9A84E");
        var folderTab = ColorTranslator.FromHtml("#B9893A");
        var metal = ColorTranslator.FromHtml("#9AA0AA");
        var s = scale;
        switch (glyph)
        {
            case Glyph.Folder:
            case Glyph.Star:
            {
                using (var tab = new SolidBrush(folderTab)) g.FillPath(tab, SettingsAppearance.Rounded(new RectangleF(2 * s, 3.5f * s, 7 * s, 4 * s), 1.2f * s));
                using (var body = new SolidBrush(folderFill)) g.FillPath(body, SettingsAppearance.Rounded(new RectangleF(2 * s, 5.5f * s, 14 * s, 9.5f * s), 1.5f * s));
                if (glyph == Glyph.Star)
                {
                    var centre = new PointF(9 * s, 10.3f * s);
                    var points = Enumerable.Range(0, 10).Select(i =>
                    {
                        var radius = (i % 2 == 0 ? 3.6f : 1.5f) * s;
                        var angle = Math.PI / 5 * i - Math.PI / 2;
                        return new PointF(centre.X + radius * (float)Math.Cos(angle), centre.Y + radius * (float)Math.Sin(angle));
                    }).ToArray();
                    using var star = new SolidBrush(ColorTranslator.FromHtml("#FFF4D6"));
                    g.FillPolygon(star, points);
                }
                break;
            }
            case Glyph.Drive:
            case Glyph.NetworkDrive:
            {
                using (var body = new SolidBrush(metal)) g.FillPath(body, SettingsAppearance.Rounded(new RectangleF(1.5f * s, 6 * s, 15 * s, 7 * s), 1.6f * s));
                using (var light = new SolidBrush(glyph == Glyph.NetworkDrive ? SettingsAppearance.Accent : SettingsAppearance.Good))
                    g.FillEllipse(light, 12.2f * s, 8.6f * s, 2 * s, 2 * s);
                if (glyph == Glyph.NetworkDrive)
                {
                    using var cable = new Pen(metal, 1.4f * s);
                    g.DrawLine(cable, 9 * s, 13 * s, 9 * s, 16.5f * s);
                    g.DrawLine(cable, 4 * s, 16.5f * s, 14 * s, 16.5f * s);
                }
                break;
            }
            case Glyph.Computer:
            {
                using (var screen = new Pen(metal, 1.6f * s)) g.DrawPath(screen, SettingsAppearance.Rounded(new RectangleF(2 * s, 3 * s, 14 * s, 9.5f * s), 1.5f * s));
                using (var glass = new SolidBrush(SettingsAppearance.Accent)) g.FillRectangle(glass, 3.6f * s, 4.6f * s, 10.8f * s, 6.3f * s);
                using var stand = new SolidBrush(metal);
                g.FillRectangle(stand, 8 * s, 12.5f * s, 2 * s, 2.5f * s);
                g.FillPath(stand, SettingsAppearance.Rounded(new RectangleF(5 * s, 14.5f * s, 8 * s, 1.8f * s), 0.8f * s));
                break;
            }
            case Glyph.Network:
            {
                using var pen = new Pen(metal, 1.4f * s);
                using var node = new SolidBrush(SettingsAppearance.Accent);
                g.DrawLine(pen, 9 * s, 5 * s, 9 * s, 10 * s);
                g.DrawLine(pen, 4 * s, 10 * s, 14 * s, 10 * s);
                g.DrawLine(pen, 4 * s, 10 * s, 4 * s, 13 * s);
                g.DrawLine(pen, 14 * s, 10 * s, 14 * s, 13 * s);
                g.FillPath(node, SettingsAppearance.Rounded(new RectangleF(6 * s, 1.5f * s, 6 * s, 4.5f * s), 1 * s));
                g.FillPath(node, SettingsAppearance.Rounded(new RectangleF(1.5f * s, 12.5f * s, 5 * s, 4 * s), 1 * s));
                g.FillPath(node, SettingsAppearance.Rounded(new RectangleF(11.5f * s, 12.5f * s, 5 * s, 4 * s), 1 * s));
                break;
            }
        }
        return bitmap;
    }
}

// Resumes on a control's UI thread even when no WinForms synchronization context is installed.
internal readonly struct UiThread(Control control) : INotifyCompletion
{
    public UiThread GetAwaiter() => this;
    public bool IsCompleted => !control.InvokeRequired;
    public void OnCompleted(Action continuation) => control.BeginInvoke(continuation);
    public void GetResult() { }
}

// Long folder names end in an ellipsis instead of scrolling the whole tree sideways.
internal sealed class FolderTreeView : TreeView
{
    private const int TVS_NOHSCROLL = 0x8000;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.Style |= TVS_NOHSCROLL;
            return parameters;
        }
    }
}
