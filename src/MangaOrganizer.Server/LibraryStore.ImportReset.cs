using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MangaOrganizer.Server;

internal sealed partial class LibraryStore
{
    private static bool MatchesImportRevision(SqliteCommand command, long? revision)
    {
        if (revision is null) return true;
        command.CommandText = "SELECT import_revision FROM library_folder WHERE root_id = $root AND kind IN ('import', 'both');";
        return command.ExecuteScalar() is long current && current == revision;
    }

    public void ResetImportEvidence(Guid[] roots)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = database.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$roots", JsonSerializer.Serialize(roots.Select(root => root.ToString())));
        command.CommandText = """
            SELECT COUNT(*) FROM library_folder folder JOIN library_root root ON root.id = folder.root_id
            WHERE lower(folder.root_id) IN (SELECT value FROM json_each($roots))
                AND folder.kind IN ('import', 'both')
                AND root.state NOT IN ('scanning', 'queued', 'paused', 'unavailable')
                AND NOT EXISTS (SELECT 1 FROM file_operation op
                    WHERE op.state IN ('applying', 'restoring') AND op.content_id IN (
                        SELECT f.content_id FROM library_file f WHERE f.root_id = folder.root_id));
            """;
        if ((long)command.ExecuteScalar()! != roots.Length)
            throw new MaintenanceResetException("Select available Import folders and wait for their scans and file operations to finish.");

        command.Parameters.AddWithValue("$queueRoot", DBNull.Value);
        command.Parameters.AddWithValue("$queueSeries", DBNull.Value);
        command.CommandText = "WITH unresolved AS (" + UnresolvedSeries + """
            )
            INSERT INTO metadata_suggestion(series_key, title, revision, queued, requested_at)
            SELECT series_key, MIN(title), lower(hex(randomblob(16))), 1, unixepoch()
            FROM unresolved WHERE lower(root_id) IN (SELECT value FROM json_each($roots)) AND NOT conflict
            GROUP BY series_key
            ON CONFLICT(series_key) DO UPDATE SET title = excluded.title, revision = excluded.revision,
                queued = 1, requested_at = excluded.requested_at, candidates = NULL, retry_at = NULL,
                message = NULL, priority = 0;
            UPDATE library_folder SET import_revision = import_revision + 1
            WHERE lower(root_id) IN (SELECT value FROM json_each($roots));
            UPDATE library_file SET refresh_import_evidence = 1
            WHERE lower(root_id) IN (SELECT value FROM json_each($roots)) AND volume_hint IS NOT NULL AND chapter_hint IS NULL
                AND NOT EXISTS (SELECT 1 FROM content_metadata cm WHERE cm.content_id = library_file.content_id)
                AND NOT EXISTS (SELECT 1 FROM series_metadata_binding binding WHERE binding.root_id = library_file.root_id
                    AND binding.series_key = library_file.series_key);
            DELETE FROM inferred_volume_chapters WHERE content_id IN (
                SELECT content_id FROM library_file WHERE refresh_import_evidence = 1
                    AND lower(root_id) IN (SELECT value FROM json_each($roots)))
                AND NOT EXISTS (SELECT 1 FROM library_file shared
                    WHERE shared.content_id = inferred_volume_chapters.content_id AND (
                        lower(shared.root_id) NOT IN (SELECT value FROM json_each($roots)) OR NOT shared.refresh_import_evidence
                    ))
                AND NOT EXISTS (SELECT 1 FROM content_metadata cm WHERE cm.content_id = inferred_volume_chapters.content_id);
            DELETE FROM import_file_split AS split WHERE EXISTS (
                SELECT 1 FROM library_file f WHERE f.id = split.file_id AND f.content_id = split.content_id
                    AND lower(f.root_id) IN (SELECT value FROM json_each($roots))
                    AND NOT EXISTS (SELECT 1 FROM content_metadata cm WHERE cm.content_id = f.content_id)
                    AND NOT EXISTS (SELECT 1 FROM series_metadata_binding binding WHERE binding.root_id = f.root_id
                        AND binding.series_key = f.series_key)
                    AND NOT EXISTS (SELECT 1 FROM file_association_review review WHERE review.file_id = f.id
                        AND review.content_id = f.content_id)
            );
            DELETE FROM intake_review_queue WHERE lower(root_id) IN (SELECT value FROM json_each($roots))
                AND state IN ('queued', 'review');
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }
}
