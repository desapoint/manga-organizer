using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MangaOrganizer.Server;

internal sealed partial class LibraryStore
{
    private const string ManifestChapterLabels = """
        SELECT DISTINCT manifest.volume, chapter.value AS chapter
        FROM edition_volume_manifest manifest, json_each(manifest.chapters) chapter
        WHERE manifest.work_key IN (
        """ + " " + GroupWorkKeys + ")";

    private const string VerifiedChapterLabels = ManifestChapterLabels + " UNION SELECT volume, chapter FROM (" + VolumeLinks + ")";

    private const string CompletedChapterNumbers = """
        SELECT DISTINCT CAST(chapter AS INTEGER) FROM chapter_completion
        WHERE owner_id = $owner AND work_key IN (
        """ + " " + GroupWorkKeys + """
        ) AND CAST(CAST(chapter AS INTEGER) AS TEXT) = chapter AND CAST(chapter AS INTEGER) BETWEEN 1 AND $released
        """;

    private const string AllChapterNumbers = """
        SELECT 1 WHERE $released >= 1
        UNION ALL SELECT value + 1 FROM numbers WHERE value < $released
        """;

    private const string ChapterCompletionOverride = $$"""
        COALESCE(status.completed, local.completed, unnumbered.completed, old_number.completed, (
            SELECT MAX(related.completed) FROM chapter_completion related
            WHERE related.owner_id = $owner AND related.work_key IN ({{GroupWorkKeys}})
                AND related.chapter = label.chapter
                AND (related.volume = label.volume OR n.occurrences = 1 AND related.volume = '')
        ), volume_mark.completed)
        """;

    private static string ChapterCatalog(bool published, bool progressOnly = false, bool includeManualCompletion = false) =>
        "WITH RECURSIVE coverage AS MATERIALIZED (" + ScopedGroupCoverage(published)
        + "), readable_files AS (" + ReadableGroupFiles + SeriesVisibility(published) + $$"""
        ), readable AS (SELECT DISTINCT content_id FROM readable_files),
        volume_archives AS (
            SELECT coverage.content_id FROM coverage GROUP BY coverage.content_id HAVING COUNT(*) > 1
            UNION
            SELECT f.content_id FROM library_file_numbered f JOIN readable USING (content_id)
            WHERE f.root_id = $root AND {{GroupSeriesKeys}} AND f.volume_hint IS NOT NULL AND f.chapter_hint IS NULL
        ), verified AS (
            {{VerifiedChapterLabels}}
        ), identified AS MATERIALIZED (
            SELECT volume, chapter FROM coverage
            UNION
            SELECT volume, chapter FROM verified
        ), numbers(value) AS (
            {{(progressOnly ? CompletedChapterNumbers : AllChapterNumbers)}}
        ), labels AS MATERIALIZED (
            SELECT volume, chapter FROM identified
            UNION ALL
            SELECT '', CAST(n.value AS TEXT) FROM numbers n
            WHERE NOT EXISTS (SELECT 1 FROM identified i WHERE i.chapter = CAST(n.value AS TEXT))
        ), numbering AS (SELECT chapter, COUNT(*) AS occurrences FROM labels GROUP BY chapter),
        volume_marks AS ({{VolumeMarks}}),
        catalog AS (
            SELECT label.volume, label.chapter, COUNT(readable.content_id) AS readable_count, MIN(readable.content_id) AS content_id,
                COUNT(c.content_id) = 0 AS missing,
                COALESCE({{ChapterCompletionOverride}}, MAX(COALESCE(p.completed, 0))) AS completed,
                {{(includeManualCompletion ? ChapterCompletionOverride + " AS manual_completed," : "")}}
                MAX(CASE WHEN readable.content_id = COALESCE(pref.content_id, local_pref.content_id, (
                    SELECT MIN(other.content_id) FROM preferred_chapter_release other
                    WHERE other.owner_id = $owner AND other.work_key IN (
            {{GroupWorkKeys}}
                    ) AND other.volume = label.volume AND other.chapter = label.chapter
                )) THEN readable.content_id END) AS preferred, metadata.title,
                EXISTS(SELECT 1 FROM canonical_chapter ref JOIN canonical_chapter_mapping mapping
                    ON ref.id IN (mapping.source_id, mapping.target_id)
                    WHERE ref.source = '' AND ref.volume = label.volume AND ref.label = label.chapter
                        AND ref.work_key IN ({{GroupWorkKeys}})) AS mapped,
                CASE WHEN COUNT(readable.content_id) = 1 THEN MAX(COALESCE(p.page_count, content.archive_page_count)) END AS page_count,
                COUNT(readable.content_id) = 1 AND MAX(volume_archives.content_id IS NOT NULL) AS from_volume_archive,
                MAX(p.page_index) AS page_index
            FROM labels label JOIN numbering n ON n.chapter = label.chapter
            LEFT JOIN coverage c ON c.volume = label.volume AND c.chapter = label.chapter
            LEFT JOIN volume_marks volume_mark ON volume_mark.volume = label.volume
            LEFT JOIN readable ON readable.content_id = c.content_id
            LEFT JOIN library_content content ON content.id = readable.content_id
            LEFT JOIN volume_archives ON volume_archives.content_id = readable.content_id
            LEFT JOIN reading_progress p ON p.owner_id = $owner AND p.content_id = c.content_id
            LEFT JOIN chapter_completion status ON status.owner_id = $owner AND status.work_key = $work
                AND status.volume = label.volume AND status.chapter = label.chapter
            LEFT JOIN chapter_completion local ON local.owner_id = $owner AND local.work_key = $localWork
                AND local.volume = label.volume AND local.chapter = label.chapter
            LEFT JOIN chapter_completion unnumbered ON unnumbered.owner_id = $owner AND unnumbered.work_key = $work
                AND label.volume <> '' AND n.occurrences = 1 AND unnumbered.volume = '' AND unnumbered.chapter = label.chapter
            LEFT JOIN chapter_completion old_number ON old_number.owner_id = $owner AND old_number.work_key = $localWork
                AND label.volume <> '' AND n.occurrences = 1 AND old_number.volume = '' AND old_number.chapter = label.chapter
            LEFT JOIN preferred_chapter_release pref ON pref.owner_id = $owner AND pref.work_key = $work
                AND pref.volume = label.volume AND pref.chapter = label.chapter
            LEFT JOIN preferred_chapter_release local_pref ON local_pref.owner_id = $owner AND local_pref.work_key = $localWork
                AND local_pref.volume = label.volume AND local_pref.chapter = label.chapter
            LEFT JOIN series_release_metadata metadata ON metadata.series_id = $work
                AND metadata.volume = label.volume AND metadata.chapter = label.chapter
            GROUP BY label.volume, label.chapter
        )
        """;

    private static string ListedChapterCatalog(bool published) => ChapterCatalog(published) + $$"""
        , references_for_chapter AS MATERIALIZED (
            SELECT ref.*, COALESCE(mapping.target_id, ref.id) AS canonical_id
            FROM canonical_chapter ref LEFT JOIN canonical_chapter_mapping mapping ON mapping.source_id = ref.id
            WHERE ref.work_key IN ({{GroupWorkKeys}}) AND (mapping.target_id IS NOT NULL OR EXISTS(
                SELECT 1 FROM canonical_chapter_mapping child WHERE child.target_id = ref.id))
        ), linked AS (
            {{CanonicalReleaseCoverage}}
        ), volume_links AS (
            {{VolumeLinks}}
        ), choices AS (
            SELECT COALESCE(link.volume, ref.volume) AS volume, ref.label AS chapter, COUNT(DISTINCT readable.content_id) AS count
            FROM references_for_chapter ref JOIN linked USING(canonical_id)
            JOIN readable USING(content_id)
            LEFT JOIN volume_links link ON ref.volume = '' AND link.chapter = ref.label
            WHERE ref.source = ''
            GROUP BY COALESCE(link.volume, ref.volume), ref.label
        ), listed AS (
            SELECT catalog.volume, catalog.chapter, COALESCE(choices.count, catalog.readable_count) AS readable_count,
                catalog.content_id, catalog.missing AND choices.count IS NULL AS missing,
                catalog.completed, catalog.preferred, catalog.title, catalog.mapped OR choices.count IS NOT NULL AS mapped,
                catalog.page_count, catalog.from_volume_archive, catalog.page_index,
                volume_links.chapter IS NOT NULL AS volume_linked
            FROM catalog LEFT JOIN choices USING(volume, chapter)
            LEFT JOIN volume_links USING(volume, chapter)
        )
        """;

    public CatalogPage<LibraryChapter>? ReadChapterCatalog(Guid root, string series, Guid owner, bool published, string? volume,
        string search, int offset, int limit, string? availability = null, string? reading = null)
    {
        using var database = OpenDatabase();
        RegisterTitleSearch(database);
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published)) return null;

        var metadata = ReadMetadata(command);
        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$released", metadata?.TotalChapters ?? 0);
        command.Parameters.AddWithValue("$filterVolume", (object?)volume ?? DBNull.Value);
        command.Parameters.AddWithValue("$search", search);
        command.Parameters.AddWithValue("$availability", (object?)availability ?? DBNull.Value);
        command.Parameters.AddWithValue("$reading", (object?)reading ?? DBNull.Value);
        command.Parameters.AddWithValue("$offset", offset);
        command.Parameters.AddWithValue("$limit", limit);
        const string filter = """
             WHERE ($filterVolume IS NULL OR volume = $filterVolume)
                AND ($search = '' OR instr(chapter, $search) > 0 OR instr(volume, $search) > 0 OR title_contains(COALESCE(title, ''), $search))
                AND ($availability IS NULL OR $availability = 'owned' AND NOT missing
                    OR $availability = 'missing' AND missing OR $availability = 'multiple' AND readable_count > 1)
                AND ($reading IS NULL OR completed = ($reading = 'read'))
            """;
        var catalog = ListedChapterCatalog(published);
        command.CommandText = catalog + " SELECT COUNT(*) FROM listed" + filter;
        var total = (long)command.ExecuteScalar()!;
        command.CommandText = catalog + " SELECT volume, chapter, readable_count, content_id, missing, completed, preferred, title, mapped, page_count, from_volume_archive, page_index, volume_linked FROM listed"
            + filter + " ORDER BY chapter NOT GLOB '[0-9]*', CAST(chapter AS REAL), CAST(volume AS REAL), volume, chapter LIMIT $limit OFFSET $offset;";
        var items = new List<LibraryChapter>(limit);
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            var label = rows.GetString(0);
            var readableCount = rows.GetInt32(2);
            var completed = rows.GetBoolean(5);
            var mapped = rows.GetBoolean(8);
            var pageCount = ReadInt(rows, 9);
            var fromVolumeArchive = rows.GetBoolean(10);
            var pagesRead = readableCount == 1 && !mapped && !fromVolumeArchive ? ReadPages(pageCount, ReadInt(rows, 11), completed) : null;
            items.Add(new(label.Length == 0 ? null : label, rows.GetString(1), readableCount == 1 && !rows.IsDBNull(3) ? rows.GetString(3) : null,
                readableCount, completed, ReadText(rows, 6), rows.GetBoolean(4), ReadText(rows, 7), mapped, pageCount, fromVolumeArchive, pagesRead, rows.GetBoolean(12)));
        }
        return new(total, items);
    }

    public string? AssignChapterVolumes(Guid root, string series, IReadOnlyList<SeriesChapter> chapters, string volume, Guid owner)
    {
        const string stale = "A selected chapter or volume link changed. Refresh the chapter list and try again.";
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = GroupCommand(database, transaction, root, series, published: true);
        if (!GroupExists(command, published: true) || GroupHasActiveDeletion(command)) return stale;

        var metadata = ReadMetadata(command);
        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$released", metadata?.TotalChapters ?? 0);
        command.Parameters.AddWithValue("$chapters", JsonSerializer.Serialize(chapters));
        command.Parameters.AddWithValue("$volume", volume);
        var indexed = IndexedChapterRows("library_file_numbered", "f.content_id", "f.root_id = $root AND " + GroupSeriesKeys + SeriesVisibility(true));
        command.CommandText = ChapterCatalog(true) + $$"""
            , requested AS (
                SELECT json_extract(value, '$.Chapter') AS chapter, json_extract(value, '$.Volume') AS expected
                FROM json_each($chapters)
            ), current_links AS (
                SELECT f.chapter, MIN(f.volume) AS volume, COUNT(DISTINCT f.volume) AS alternatives
                FROM chapter_volume_link f JOIN requested ON requested.chapter = f.chapter
                WHERE f.root_id = $root AND {{GroupSeriesKeys}}
                GROUP BY f.chapter
            ), fixed_labels AS (
                SELECT volume, chapter FROM ({{indexed}})
                UNION {{ManifestChapterLabels}}
            )
            SELECT requested.chapter, requested.expected, COALESCE(current_links.volume, ''),
                COALESCE(current_links.alternatives, 0),
                CASE WHEN current_links.chapter IS NULL THEN
                    EXISTS(SELECT 1 FROM labels WHERE labels.volume = '' AND labels.chapter = requested.chapter)
                ELSE 1 END,
                EXISTS(SELECT 1 FROM labels WHERE labels.volume = $volume AND labels.chapter = requested.chapter),
                EXISTS(SELECT 1 FROM fixed_labels WHERE fixed_labels.volume = current_links.volume AND fixed_labels.chapter = requested.chapter)
            FROM requested LEFT JOIN current_links USING(chapter);
            """;
        var pending = new List<(string Chapter, string PreviousVolume)>();
        using (var rows = command.ExecuteReader())
        {
            while (rows.Read())
            {
                var current = rows.GetString(2);
                if (rows.GetInt32(3) > 1) return stale;
                if (current == volume) continue;
                if (current != rows.GetString(1) || !rows.GetBoolean(4)) return stale;
                var label = rows.GetString(0);
                if (rows.GetBoolean(5)) return $"Volume {volume} already has chapter {label}. Choose another volume or edit the file coverage directly.";
                if (rows.GetBoolean(6)) return $"Chapter {label} in volume {current} also has indexed or verified coverage. Edit the file coverage directly to separate it.";
                pending.Add((label, current));
            }
        }

        var chapter = command.Parameters.Add("$chapter", SqliteType.Text);
        var previous = command.Parameters.Add("$previous", SqliteType.Text);
        foreach (var target in pending)
        {
            chapter.Value = target.Chapter;
            previous.Value = target.PreviousVolume;
            command.CommandText = target.PreviousVolume.Length == 0 ? """
                INSERT INTO chapter_volume_link(root_id, series_key, chapter, volume)
                VALUES($root, $series, $chapter, $volume);
                """ : """
                UPDATE chapter_volume_link AS f SET volume = $volume WHERE f.root_id = $root AND f.chapter = $chapter AND
                """ + " " + GroupSeriesKeys + ";";
            command.ExecuteNonQuery();
            // Replace any state left at the destination by an earlier assignment with the current chapter state.
            command.CommandText = $$"""
                DELETE FROM chapter_completion WHERE volume = $volume AND chapter = $chapter AND work_key IN ({{GroupWorkKeys}});
                UPDATE chapter_completion SET volume = $volume
                    WHERE volume = $previous AND chapter = $chapter AND work_key IN ({{GroupWorkKeys}});
                DELETE FROM preferred_chapter_release WHERE volume = $volume AND chapter = $chapter AND work_key IN ({{GroupWorkKeys}});
                UPDATE preferred_chapter_release SET volume = $volume
                    WHERE volume = $previous AND chapter = $chapter AND work_key IN ({{GroupWorkKeys}});
                DELETE FROM series_release_metadata WHERE volume = $volume AND chapter = $chapter AND series_id = $work;
                UPDATE series_release_metadata SET volume = $volume
                    WHERE volume = $previous AND chapter = $chapter AND series_id = $work;
                """;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
        return null;
    }
}
