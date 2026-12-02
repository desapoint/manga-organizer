using System.Text.Json;

namespace MangaOrganizer.Server;

internal sealed partial class LibraryStore
{
    private const string VolumeMarks = $$"""
        SELECT volume, completed FROM (
            SELECT volume, completed, ROW_NUMBER() OVER (PARTITION BY volume
                ORDER BY work_key = $work DESC, work_key = $localWork DESC, completed, work_key) AS priority
            FROM volume_completion WHERE owner_id = $owner AND work_key IN ({{GroupWorkKeys}})
        ) WHERE priority = 1
        """;

    private static string VolumeStatusCatalog(bool published, bool progressOnly = false) =>
        ChapterCatalog(published, progressOnly) + $$"""
        , covered AS (SELECT * FROM coverage),
        archives_by_volume AS ({{GroupVolumeArchives}}),
        archive_completion AS (
            SELECT a.volume, MAX(COALESCE(p.completed, 0)) AS completed
            FROM archives_by_volume a JOIN readable USING(content_id)
            LEFT JOIN reading_progress p ON p.owner_id = $owner AND p.content_id = a.content_id
            GROUP BY a.volume
        ), chapter_status AS (
            SELECT volume, SUM(completed) AS read_count, COUNT(*) AS chapter_count,
                CASE WHEN COUNT(*) = COUNT(CASE WHEN NOT from_volume_archive AND NOT mapped THEN page_count END)
                    THEN SUM(page_count) END AS page_count,
                MAX(NOT missing) AS owned, MIN(completed) AS completed
            FROM catalog GROUP BY volume
        ), volume_numbers AS (
            SELECT volume FROM archive_completion
            UNION SELECT volume FROM chapter_status WHERE volume <> ''
            UNION SELECT volume FROM volume_marks
        ), volume_status AS (
            SELECT v.volume, COALESCE(chapter_status.completed, m.completed, archive_completion.completed, 0) AS completed
            FROM volume_numbers v LEFT JOIN volume_marks m USING(volume)
            LEFT JOIN archive_completion USING(volume) LEFT JOIN chapter_status USING(volume)
        )
        """;

    public bool SaveVolumeCompletion(Guid root, string series, string volume, Guid owner, bool completed) =>
        SaveVolumeCompletions(root, series, [volume], owner, completed);

    public bool SaveVolumeCompletions(Guid root, string series, IReadOnlyList<string> volumes, Guid owner, bool completed)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = GroupCommand(database, transaction, root, series, published: true);
        if (!GroupExists(command, published: true)) return false;

        var released = ReadMetadata(command)?.TotalVolumes ?? 0;
        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$volumes", JsonSerializer.Serialize(volumes));
        command.Parameters.AddWithValue("$completed", completed);
        command.Parameters.AddWithValue("$releasedVolumes", released);
        command.CommandText = "WITH covered AS (" + ScopedGroupCoverage(true) + "), verified AS (" + VerifiedChapterLabels + $$"""
        ), targets AS (SELECT value AS volume FROM json_each($volumes))
        INSERT INTO volume_completion(owner_id, work_key, volume, completed)
        SELECT $owner, $work, target.volume, $completed FROM targets target
        WHERE (CAST(CAST(target.volume AS INTEGER) AS TEXT) = target.volume AND CAST(target.volume AS INTEGER) BETWEEN 1 AND $releasedVolumes)
            OR EXISTS(SELECT 1 FROM covered c WHERE c.volume = target.volume)
            OR EXISTS(SELECT 1 FROM verified v WHERE v.volume = target.volume)
            OR EXISTS(
                SELECT 1 FROM library_file_numbered f WHERE f.root_id = $root AND {{GroupSeriesKeys}}
                    AND f.volume_hint = target.volume AND NOT EXISTS(SELECT 1 FROM covered c WHERE c.content_id = f.content_id)
                {{SeriesVisibility(true)}}
            )
        ON CONFLICT(owner_id, work_key, volume) DO UPDATE SET completed = excluded.completed;
        """;
        if (command.ExecuteNonQuery() != volumes.Count) return false;

        command.CommandText = "WITH covered AS (" + ScopedGroupCoverage(true) + "), verified AS (" + VerifiedChapterLabels + $$"""
        ), linked AS (
            SELECT volume, chapter FROM covered WHERE volume IN (SELECT value FROM json_each($volumes))
            UNION SELECT volume, chapter FROM verified WHERE volume IN (SELECT value FROM json_each($volumes))
        ), refs AS (
            SELECT ref.*, COALESCE(mapping.target_id, ref.id) AS canonical_id
            FROM canonical_chapter ref LEFT JOIN canonical_chapter_mapping mapping ON mapping.source_id = ref.id
            WHERE ref.source = '' AND ref.work_key IN ({{GroupWorkKeys}})
        ), affected AS (
            SELECT $work AS work_key, volume, chapter FROM linked
            UNION
            SELECT ref.work_key, ref.volume, ref.label
            FROM refs ref
            WHERE ref.canonical_id IN (
                SELECT anchor.canonical_id FROM refs anchor JOIN linked ON anchor.label = linked.chapter
                WHERE anchor.volume = linked.volume OR anchor.volume = '' AND EXISTS(
                    SELECT 1 FROM ({{VolumeLinks}}) link WHERE link.volume = linked.volume AND link.chapter = linked.chapter
                )
            )
        )
        INSERT INTO chapter_completion(owner_id, work_key, volume, chapter, completed)
        SELECT $owner, work_key, volume, chapter, $completed FROM affected WHERE true
        ON CONFLICT(owner_id, work_key, volume, chapter) DO UPDATE SET completed = excluded.completed;
        """;
        command.ExecuteNonQuery();
        RecordChapterIdentities(database, command, GroupWorkKeys);
        transaction.Commit();
        return true;
    }
}
