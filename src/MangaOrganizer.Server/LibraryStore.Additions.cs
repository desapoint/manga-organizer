using Microsoft.Data.Sqlite;

namespace MangaOrganizer.Server;

internal sealed partial class LibraryStore
{
    // A row with no date represents a file already in Library when this feature was installed.
    // Keep the record across managed quarantine so restoration can reuse the original file ID.
    private const string LibraryAddedAt = """
        (SELECT added_at FROM library_addition a WHERE a.file_id = f.id AND a.content_id = f.content_id)
        """;

    internal static void InitializeLibraryAdditions(SqliteCommand command) =>
        WriteLibraryAdditions(command, "1", "NULL");

    private static void RecordLibraryAdditions(SqliteCommand command, string scope)
    {
        var added = WriteLibraryAdditions(command, scope, "strftime('%Y-%m-%dT%H:%M:%fZ', 'now')");
        QueueReaderDetections(command, scope, reconsider: added > 0);
    }

    private static int WriteLibraryAdditions(SqliteCommand command, string scope, string addedAt)
    {
        command.CommandText = "INSERT OR IGNORE INTO library_addition(file_id, content_id, added_at) SELECT f.id, f.content_id, " +
            addedAt + " FROM library_file f WHERE (" + scope + ")" + LibraryVisibility + """
            AND NOT EXISTS (
                SELECT 1 FROM library_addition a WHERE a.file_id = f.id AND a.content_id = f.content_id
            );
            """;
        return command.ExecuteNonQuery();
    }

    private static void RecordGroupAdditions(SqliteCommand command) => RecordLibraryAdditions(command, """
        (f.root_id = $root AND f.series_key = $series)
        OR f.content_id IN (SELECT peer.content_id FROM library_file peer WHERE peer.root_id = $root AND peer.series_key = $series)
        """);
}
