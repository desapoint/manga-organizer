using Microsoft.Data.Sqlite;

namespace MangaOrganizer.Server;

internal sealed partial class LibraryStore
{
    private static CoverReadingProgress ReadCoverProgress(SqliteCommand command, Guid root, int totalChapters,
        int totalVolumes, bool started)
    {
        var view = ReadDefaultInventoryView(command, totalChapters, totalVolumes);
        (long read, long total) counts = view switch
        {
            "chapters" when !started && totalChapters > 0 => (0, totalChapters),
            "chapters" => ReadChapterProgress(command, root, totalChapters),
            "volumes" when !started && totalVolumes > 0 => (0, totalVolumes),
            "volumes" => ReadVolumeProgress(command, totalVolumes),
            _ when started => ReadFileProgress(command),
            _ => (0, 0),
        };
        var status = counts.total > 0 && counts.read == counts.total ? "completed" : started ? "reading" : "unstarted";
        return new(status, view == "files" ? null : view, counts.read, counts.total);
    }

    private static (long, long) ReadChapterProgress(SqliteCommand command, Guid root, int released)
    {
        AddWorkKey(command, root);
        // Include tracked chapters without materializing every missing released chapter.
        command.Parameters.AddWithValue("$released", released);
        command.CommandText = ChapterCatalog(true, progressOnly: true) + """
            SELECT CASE WHEN $totalChapters > 0 THEN COUNT(DISTINCT CASE WHEN completed
                        AND CAST(CAST(chapter AS INTEGER) AS TEXT) = chapter
                        AND CAST(chapter AS INTEGER) BETWEEN 1 AND $totalChapters THEN chapter END)
                    ELSE COALESCE(SUM(completed), 0) END, COUNT(*)
            FROM catalog;
            """;
        using var rows = command.ExecuteReader();
        rows.Read();
        return (rows.GetInt64(0), released > 0 ? released : rows.GetInt64(1));
    }

    private static (long, long) ReadVolumeProgress(SqliteCommand command, int released)
    {
        command.CommandText = "WITH covered AS (" + ScopedGroupCoverage(true) + "), volumes AS (" + GroupVolumeArchives
            + "), readable AS (" + ReadableGroupFiles + SeriesVisibility(true) + """
            )
            SELECT COUNT(DISTINCT CASE WHEN progress.completed THEN volume END), COUNT(DISTINCT volume)
            FROM volumes JOIN readable USING(content_id)
            LEFT JOIN reading_progress progress ON progress.content_id = volumes.content_id AND progress.owner_id = $owner
            WHERE $totalVolumes = 0 OR CAST(CAST(volume AS INTEGER) AS TEXT) = volume
                AND CAST(volume AS INTEGER) BETWEEN 1 AND $totalVolumes;
            """;
        using var rows = command.ExecuteReader();
        rows.Read();
        return (rows.GetInt64(0), released > 0 ? released : rows.GetInt64(1));
    }

    private static (long, long) ReadFileProgress(SqliteCommand command)
    {
        command.CommandText = "WITH readable AS (" + ReadableGroupFiles + SeriesVisibility(true) + """
            )
            SELECT COUNT(DISTINCT CASE WHEN progress.completed THEN readable.content_id END), COUNT(DISTINCT readable.content_id)
            FROM readable LEFT JOIN reading_progress progress ON progress.content_id = readable.content_id AND progress.owner_id = $owner;
            """;
        using var rows = command.ExecuteReader();
        rows.Read();
        return (rows.GetInt64(0), rows.GetInt64(1));
    }
}
