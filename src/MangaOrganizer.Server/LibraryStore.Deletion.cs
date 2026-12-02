using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MangaOrganizer.Server;

internal sealed record DeletionAsset(string? FileId, string? ContentId, string RelativePath, long Size, byte[]? Hash,
    string SeriesKey, string? Title, string? Volume, string? Chapter);
internal sealed record DeletionSelection(string RootPath, DeletionAsset[] Media, DeletionAsset[] Covers);

internal sealed partial class LibraryStore
{
    public DeletionSelection ReadDeletionSelection(Guid root, string scope, string[] ids)
    {
        using var database = OpenCoverDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        return ReadDeletionSelection(database, transaction, root, scope, ids);
    }

    private static string? ReadDeletionRoot(SqliteCommand command, string scope)
    {
        command.CommandText = """
            SELECT f.path FROM library_folder f JOIN library_root r ON r.id = f.root_id
            WHERE f.root_id = $root AND f.allow_deletion = 1
                AND (f.kind = 'both' OR f.kind = $kind)
                AND r.state NOT IN ('queued', 'scanning', 'unavailable')
                AND NOT EXISTS(SELECT 1 FROM file_operation op
                    WHERE op.state IN ('applying', 'restoring')
                        AND $root IN (op.source_root, op.target_root, op.quarantine_keep_root));
            """;
        command.Parameters.AddWithValue("$kind", scope == "library-series" ? "library" : "import");
        return command.ExecuteScalar() as string;
    }

    private static DeletionSelection ReadDeletionSelection(SqliteConnection database, SqliteTransaction transaction,
        Guid root, string scope, string[] ids)
    {
        using var command = scope == "library-series" ? GroupCommand(database, transaction, root, ids[0], published: true)
            : database.CreateCommand();
        command.Transaction = transaction;
        if (scope != "library-series") command.Parameters.AddWithValue("$root", root);
        if (ReadDeletionRoot(command, scope) is not { } path)
            throw new FileOperationException("Enable reviewed deletion for this folder and wait for any scan or file operation to finish.");
        if (scope == "library-series" && !GroupExists(command, published: true))
            throw new FileOperationException("This series is no longer in the library.");

        command.Parameters.AddWithValue("$selected", JsonSerializer.Serialize(ids));
        var filter = scope switch
        {
            "library-series" => GroupSeriesKeys,
            "import-series" => "f.series_key IN (SELECT value FROM json_each($selected))",
            _ => "f.id IN (SELECT value FROM json_each($selected))"
        };
        command.CommandText = $$"""
            SELECT f.id, f.content_id, f.relative_path, f.size, c.sha256, f.series_key, f.series_title, f.volume_hint, f.chapter_hint
            FROM library_file f LEFT JOIN library_content c ON c.id = f.content_id
            WHERE f.root_id = $root AND {{filter}} ORDER BY f.relative_path;
            """;
        var files = new List<DeletionAsset>();
        using (var rows = command.ExecuteReader())
            while (rows.Read()) files.Add(new(rows.GetString(0), ReadText(rows, 1), rows.GetString(2), rows.GetInt64(3),
                rows.IsDBNull(4) ? null : rows.GetFieldValue<byte[]>(4), rows.GetString(5), ReadText(rows, 6), ReadText(rows, 7), ReadText(rows, 8)));
        var seriesKeys = files.Select(file => file.SeriesKey).ToHashSet(StringComparer.Ordinal);
        if (files.Count == 0 || files.Any(file => file.ContentId is null || file.Hash is null) ||
            scope == "import-series" && !seriesKeys.SetEquals(ids) || scope == "import-files" && files.Count != ids.Length)
            throw new FileOperationException("The selection changed or contains unverified files. Refresh the inventory and try again.");
        if (scope == "import-files") return new(path, files.ToArray(), []);

        command.Parameters.AddWithValue("$groups", JsonSerializer.Serialize(seriesKeys));
        command.CommandText = """
            SELECT relative_path, series_key, image_sha FROM artwork.folder_cover
            WHERE root_id = $root AND series_key IN (SELECT value FROM json_each($groups))
            UNION
            SELECT relative_path, series_key, sha256 FROM library_series_cover
            WHERE root_id = $root AND archive_entry IS NULL AND series_key IN (SELECT value FROM json_each($groups))
            ORDER BY relative_path;
            """;
        var covers = new List<DeletionAsset>();
        using (var rows = command.ExecuteReader())
            while (rows.Read()) covers.Add(new(null, null, rows.GetString(0), 0, rows.GetFieldValue<byte[]>(2),
                rows.GetString(1), null, null, null));
        return new(path, files.ToArray(), covers.ToArray());
    }

    public FileOperation[] BeginDeletion(Guid root, string scope, string[] ids, DeletionSelection selection, FileOperation[] operations)
    {
        using var database = OpenCoverDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        var current = ReadDeletionSelection(database, transaction, root, scope, ids);
        if (current.RootPath != selection.RootPath ||
            JsonSerializer.Serialize(current.Media) != JsonSerializer.Serialize(selection.Media) ||
            selection.Covers.Any(cover => !current.Covers.Any(item => item.RelativePath == cover.RelativePath &&
                item.SeriesKey == cover.SeriesKey && item.Hash!.AsSpan().SequenceEqual(cover.Hash))))
            throw new FileOperationException("The selection changed after preview. Review it again.");
        using var command = database.CreateCommand();
        command.Transaction = transaction;
        var prepared = new List<FileOperation>(operations.Length);
        foreach (var item in operations)
        {
            var operation = item;
            if (operation.DeletionKind == "cover")
            {
                command.Parameters.Clear();
                command.CommandText = """
                    INSERT INTO library_content(sha256) VALUES ($hash)
                    ON CONFLICT(sha256) DO UPDATE SET sha256 = excluded.sha256 RETURNING id;
                    """;
                command.Parameters.AddWithValue("$hash", operation.Sha256);
                operation = operation with { ContentId = (string)command.ExecuteScalar()! };
            }
            WriteFileOperation(command, operation);
            prepared.Add(operation);
        }
        transaction.Commit();
        return prepared.ToArray();
    }

    public bool IsDeletionFileCurrent(FileOperation operation)
    {
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM library_file f WHERE root_id = $root AND id = $file AND
                relative_path = $path AND series_key = $series AND content_id = $content);
            """;
        command.Parameters.AddWithValue("$root", operation.SourceRoot);
        command.Parameters.AddWithValue("$file", operation.FileId);
        command.Parameters.AddWithValue("$path", operation.SourcePath);
        command.Parameters.AddWithValue("$series", operation.SeriesKey);
        command.Parameters.AddWithValue("$content", operation.ContentId);
        return (long)command.ExecuteScalar()! != 0;
    }

    private static void CleanDeletedArtwork(SqliteConnection database, SqliteTransaction transaction, FileOperation operation)
    {
        using var command = database.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$root", operation.SourceRoot);
        command.Parameters.AddWithValue("$series", operation.SeriesKey);
        command.Parameters.AddWithValue("$path", operation.SourcePath);
        command.Parameters.AddWithValue("$hash", operation.Sha256);
        command.Parameters.AddWithValue("$content", operation.ContentId);
        command.Parameters.AddWithValue("$cover", operation.DeletionKind == "cover");
        command.Parameters.AddWithValue("$seriesDeletion", operation.DeletionKind == "series");
        command.CommandText = """
            DELETE FROM artwork.folder_cover WHERE $cover AND root_id = $root AND relative_path = $path;
            DELETE FROM library_sidecar_stamp WHERE $cover AND root_id = $root AND relative_path = $path;
            DELETE FROM library_series_cover WHERE $cover AND root_id = $root AND relative_path = $path;
            DELETE FROM library_series_cover WHERE root_id = $root AND series_key = $series AND NOT EXISTS (
                SELECT 1 FROM library_file f WHERE f.root_id = $root AND f.series_key = $series);

            DELETE FROM series_cover_preference AS preference WHERE $seriesDeletion
                AND (preference.series_id IN (SELECT metadata_id FROM content_metadata WHERE content_id = $content)
                    OR preference.series_id IN (SELECT metadata_id FROM series_metadata_binding WHERE root_id = $root AND series_key = $series))
                AND NOT EXISTS (
                    SELECT 1 FROM library_file f JOIN library_folder folder ON folder.root_id = f.root_id
                    LEFT JOIN content_metadata cm ON cm.content_id = f.content_id
                    LEFT JOIN series_metadata_binding binding ON binding.root_id = f.root_id AND binding.series_key = f.series_key
                    WHERE preference.series_id IN (cm.metadata_id, binding.metadata_id));
            DELETE FROM metadata_suggestion WHERE $seriesDeletion AND series_key = $series
                AND NOT EXISTS(SELECT 1 FROM library_file f WHERE f.series_key = $series);
            DELETE FROM artwork.archive_cover WHERE archive_sha = $hash
                AND NOT EXISTS(SELECT 1 FROM library_file f WHERE f.content_id = $content);
            DELETE FROM artwork.archive_without_pages WHERE archive_sha = $hash
                AND NOT EXISTS(SELECT 1 FROM library_file f WHERE f.content_id = $content);
            DELETE FROM artwork.image WHERE sha256 NOT IN (
                SELECT image_sha FROM artwork.archive_cover
                UNION SELECT image_sha FROM artwork.folder_cover
                UNION SELECT sha256 FROM library_series_cover);
            PRAGMA artwork.incremental_vacuum(128);
            """;
        command.ExecuteNonQuery();
    }
}
