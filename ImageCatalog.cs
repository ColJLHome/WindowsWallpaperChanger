using Microsoft.Data.Sqlite;

namespace WallpaperChanger;

internal sealed record CatalogImage(string Path, long? Length, long? Modified, Size? Dimensions, long? ArchivedAt = null);

internal sealed class ImageCatalog(string databasePath)
{
    static ImageCatalog() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());

    public static ImageCatalog ForCurrentUser() => new(Path.Combine(Settings.DirectoryPath, "images.db"));

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Pooling = false, DefaultTimeout = 10
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS images (
                    location TEXT NOT NULL, image_key TEXT NOT NULL, path TEXT NOT NULL,
                    length INTEGER, modified INTEGER, width INTEGER, height INTEGER, archived_at INTEGER,
                    PRIMARY KEY (location, image_key)
                ) WITHOUT ROWID;
                CREATE INDEX IF NOT EXISTS images_archive ON images (archived_at) WHERE archived_at IS NOT NULL;
                """;
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public Dictionary<string, CatalogImage> Load(string location)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, length, modified, width, height, archived_at FROM images WHERE location = $location";
        command.Parameters.AddWithValue("$location", location.ToUpperInvariant());
        using var reader = command.ExecuteReader();
        var images = new Dictionary<string, CatalogImage>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            long? Number(int column) => reader.IsDBNull(column) ? null : reader.GetInt64(column);
            var path = reader.GetString(0);
            images[path] = new(path, Number(1), Number(2),
                reader.IsDBNull(3) ? null : new Size(reader.GetInt32(3), reader.GetInt32(4)), Number(5));
        }
        return images;
    }

    public void DeleteExpired(DateTimeOffset now, int retentionDays)
    {
        if (!File.Exists(databasePath)) return;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM images WHERE archived_at <= $cutoff";
        command.Parameters.AddWithValue("$cutoff", now.AddDays(-retentionDays).ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    public void SaveScan(string location, IReadOnlyDictionary<string, CatalogImage> previous,
        IReadOnlyDictionary<string, CatalogImage> observed, Func<string, bool> covered, DateTimeOffset now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var save = connection.CreateCommand();
        save.Transaction = transaction;
        save.CommandText = """
            INSERT OR REPLACE INTO images (location, image_key, path, length, modified, width, height)
            VALUES ($location, $key, $path, $length, $modified, $width, $height)
            """;
        var locationKey = location.ToUpperInvariant();
        save.Parameters.AddWithValue("$location", locationKey);
        var key = save.Parameters.Add("$key", SqliteType.Text);
        var path = save.Parameters.Add("$path", SqliteType.Text);
        var length = save.Parameters.Add("$length", SqliteType.Integer);
        var modified = save.Parameters.Add("$modified", SqliteType.Integer);
        var width = save.Parameters.Add("$width", SqliteType.Integer);
        var height = save.Parameters.Add("$height", SqliteType.Integer);
        foreach (var image in observed.Values)
        {
            if (previous.TryGetValue(image.Path, out var old) && old == image) continue;
            key.Value = image.Path.ToUpperInvariant();
            path.Value = image.Path;
            length.Value = (object?)image.Length ?? DBNull.Value;
            modified.Value = (object?)image.Modified ?? DBNull.Value;
            width.Value = (object?)image.Dimensions?.Width ?? DBNull.Value;
            height.Value = (object?)image.Dimensions?.Height ?? DBNull.Value;
            save.ExecuteNonQuery();
        }

        using var archive = connection.CreateCommand();
        archive.Transaction = transaction;
        archive.CommandText = "UPDATE images SET archived_at = $now WHERE location = $location AND image_key = $key AND archived_at IS NULL";
        archive.Parameters.AddWithValue("$location", locationKey);
        archive.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        var missingKey = archive.Parameters.Add("$key", SqliteType.Text);
        foreach (var image in previous.Values)
        {
            if (image.ArchivedAt != null || observed.ContainsKey(image.Path) || !covered(image.Path)) continue;
            missingKey.Value = image.Path.ToUpperInvariant();
            archive.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}
