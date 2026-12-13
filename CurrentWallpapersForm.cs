using Microsoft.VisualBasic.FileIO;

namespace WallpaperChanger;

internal sealed record ShownWallpaper(string MonitorId, string Label, string Path, string? LocalPreview = null)
{
    public override string ToString() => $"{Label} — {System.IO.Path.GetFileName(Path)}";
}

internal sealed class CurrentWallpapersForm : Form
{
    private readonly ListBox wallpapers = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly PictureBox preview = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = SettingsAppearance.Sunken };
    private readonly TextBox path = new() { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly Label detail = new() { Dock = DockStyle.Fill, AutoSize = true };
    private readonly Button delete = SettingsAppearance.Button("Delete file…", () => { });
    private int previewVersion;
    public HashSet<string> DeletedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

    public CurrentWallpapersForm(IEnumerable<ShownWallpaper> images, Icon icon)
    {
        Text = "Delete current wallpaper";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Font = new Font("Segoe UI", 10);
        ClientSize = new Size(760, 660);
        MinimumSize = new Size(600, 580);
        BackColor = SettingsAppearance.Canvas;
        ForeColor = SettingsAppearance.Ink;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(20) };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Absolute, 100));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 64));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = "Select a monitor and check the image and full path before deleting.", AutoSize = true, Dock = DockStyle.Fill }, 0, 0);
        layout.Controls.Add(wallpapers, 0, 1);
        layout.Controls.Add(preview, 0, 2);
        layout.Controls.Add(path, 0, 3);
        layout.Controls.Add(detail, 0, 4);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        var close = SettingsAppearance.Button("Close", () => { }, true);
        close.DialogResult = DialogResult.Cancel;
        buttons.Controls.Add(close);
        buttons.Controls.Add(delete);
        layout.Controls.Add(buttons, 0, 5);
        Controls.Add(layout);
        delete.Enabled = false;
        detail.ForeColor = SettingsAppearance.Muted;
        SettingsAppearance.Apply(this);
        CancelButton = close;
        wallpapers.SelectedIndexChanged += async (_, _) => await LoadPreviewAsync();
        delete.Click += (_, _) => DeleteSelected();
        wallpapers.Items.AddRange(images.Cast<object>().ToArray());
        Shown += (_, _) =>
        {
            if (wallpapers.Items.Count > 0) wallpapers.SelectedIndex = 0;
            else detail.Text = "Windows did not report any current wallpaper files.";
        };
    }

    internal static Bitmap LoadThumbnail(string imagePath, int maxWidth = 1000, int maxHeight = 600)
    {
        // Draw a detached, bounded copy so the preview never locks the source file.
        using var stream = File.OpenRead(imagePath);
        using var image = Image.FromStream(stream);
        var scale = Math.Min(1, Math.Min((double)maxWidth / image.Width, (double)maxHeight / image.Height));
        var thumbnail = new Bitmap(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
        try
        {
            using var graphics = Graphics.FromImage(thumbnail);
            graphics.Clear(Color.White);
            graphics.DrawImage(image, new Rectangle(Point.Empty, thumbnail.Size));
            return thumbnail;
        }
        catch { thumbnail.Dispose(); throw; }
    }

    private async Task LoadPreviewAsync()
    {
        var version = ++previewVersion;
        delete.Enabled = false;
        preview.Image?.Dispose();
        preview.Image = null;
        if (wallpapers.SelectedItem is not ShownWallpaper selected) { path.Clear(); return; }
        path.Text = selected.Path;
        detail.Text = "Loading preview…";
        try
        {
            var image = await Task.Run(() => LoadThumbnail(selected.LocalPreview ?? selected.Path));
            if (IsDisposed || version != previewVersion) { image.Dispose(); return; }
            preview.Image = image;
            detail.Text = CanRecycle(selected.Path)
                ? "Deletes the original file to the Recycle Bin."
                : "Deletes the original file permanently (network and removable drives have no Recycle Bin).";
            delete.Enabled = true;
        }
        catch (Exception ex)
        {
            if (!IsDisposed && version == previewVersion)
                detail.Text = "Cannot preview this file; deletion is disabled. " + ex.Message;
        }
    }

    private void DeleteSelected()
    {
        if (!delete.Enabled || wallpapers.SelectedItem is not ShownWallpaper selected) return;
        if (!ConfirmAndDelete(this, selected.Label, selected.Path)) return;
        DeletedPaths.Add(selected.Path);
        for (var i = wallpapers.Items.Count - 1; i >= 0; i--)
            if (string.Equals(((ShownWallpaper)wallpapers.Items[i]).Path, selected.Path, StringComparison.OrdinalIgnoreCase))
                wallpapers.Items.RemoveAt(i);
        if (wallpapers.Items.Count > 0) wallpapers.SelectedIndex = 0;
        else detail.Text = "Deleted. Close this window to resume wallpaper rotation.";
    }

    /// <summary>Asks once, saying whether the file goes to the Recycle Bin or is gone for good, then deletes it.</summary>
    internal static bool ConfirmAndDelete(IWin32Window? owner, string label, string filePath)
    {
        var recyclable = CanRecycle(filePath);
        var outcome = recyclable
            ? "It will be sent to the Recycle Bin."
            : "This file is on a network or removable drive, which has no Recycle Bin. It will be PERMANENTLY deleted and cannot be recovered.";
        if (MessageBox.Show(owner, $"Delete this original wallpaper file?\n\n{label}\n{filePath}\n\n{outcome}",
            recyclable ? "Delete wallpaper file?" : "Permanently delete wallpaper file?",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
        try
        {
            // This prompt is the only confirmation; it already states whether deletion is permanent.
            if (recyclable)
                FileSystem.DeleteFile(filePath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
            else
                File.Delete(filePath);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            MessageBox.Show(owner, "Could not delete the file:\n\n" + ex.Message, "WallpaperChanger", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>Only local fixed drives have a Recycle Bin; NAS shares, mapped drives and removable media do not.</summary>
    internal static bool CanRecycle(string filePath)
    {
        try
        {
            var full = System.IO.Path.GetFullPath(filePath);
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            var root = System.IO.Path.GetPathRoot(full);
            return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException) { return false; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            previewVersion++;
            preview.Image?.Dispose();
            preview.Image = null;
        }
        base.Dispose(disposing);
    }
}
