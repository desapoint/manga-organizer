using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MangaOrganizer.Server;

internal sealed record ChapterRelease(string ContentId, string RelativePath, string Format, int? PageIndex, int? PageCount,
    bool UnresolvedVolume = false, bool Preferred = false);
internal sealed record EditionVolume(string Id, string Edition, string Volume, string[] Chapters, string[] ContentIds,
    string[] Available, string State);
internal sealed record EditionVolumeChange(string? Edition, string? Volume, string[]? Chapters, string[]? ContentIds, string? FullVolumeContentId);

internal sealed partial class LibraryStore
{
    private const string GroupVolumeMatch = """
        ((f.volume_hint = $volume AND NOT EXISTS(SELECT 1 FROM content_chapter manual WHERE manual.content_id = f.content_id))
            OR EXISTS(SELECT 1 FROM covered c WHERE c.volume = $volume AND c.content_id = f.content_id)
            OR EXISTS(SELECT 1 FROM edition_volume_release e JOIN edition_volume_manifest m ON m.id = e.manifest_id
                WHERE m.work_key IN (
        """ + " " + GroupWorkKeys + """
                ) AND m.volume = $volume AND e.content_id = f.content_id))
        """;

    private static string GroupVolumeArchives =>
        IndexedVolumeArchives("library_file_numbered", "f.root_id = $root AND " + GroupSeriesKeys);

    private static string IndexedVolumeArchives(string source, string scope) => $$"""
        SELECT f.volume_hint AS volume, f.content_id FROM {{source}} f
        WHERE {{scope}} AND f.content_id IS NOT NULL
            AND f.volume_hint IS NOT NULL AND f.chapter_hint IS NULL
            AND NOT EXISTS(SELECT 1 FROM covered c WHERE c.content_id = f.content_id AND c.volume <> f.volume_hint)
        UNION
        SELECT volume, content_id FROM covered WHERE volume <> ''
        GROUP BY volume, content_id HAVING COUNT(DISTINCT chapter) > 1
        """;

    private const string ReadableGroupFiles = $$"""
        SELECT f.content_id, f.relative_path, f.extension FROM library_file f JOIN library_root r ON r.id = f.root_id
        WHERE f.root_id = $root AND {{GroupSeriesKeys}} AND r.state <> 'unavailable'
            AND f.content_id IS NOT NULL AND f.extension IN ('cbz', 'zip', 'cbr', 'rar')
        """;

    private static void AddWorkKey(SqliteCommand command, Guid root)
    {
        command.CommandText = "SELECT " + MetadataIdForGroup;
        var metadataId = command.ExecuteScalar() as string;
        var group = ReadSeriesGroup(command);
        var localKey = $"{root:D}/{group[0]}";
        var work = metadataId ?? localKey;
        var workKeys = group.Select(key => $"{root:D}/{key}").ToHashSet(StringComparer.Ordinal);
        workKeys.Add(work);
        if (metadataId is not null)
        {
            command.Parameters.AddWithValue("$identity", metadataId);
            command.CommandText = "SELECT previous_id FROM series_identity_alias WHERE series_id = $identity;";
            using var aliases = command.ExecuteReader();
            while (aliases.Read()) workKeys.Add(aliases.GetString(0));
        }

        command.Parameters.AddWithValue("$localWork", localKey);
        command.Parameters.AddWithValue("$work", work);
        command.Parameters.AddWithValue("$workKeys", JsonSerializer.Serialize(workKeys));
    }

    public IReadOnlyList<ChapterRelease>? ReadChapterReleases(Guid root, string series, string volume, string chapter, Guid owner, bool published)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published)) return null;

        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$volume", volume);
        command.Parameters.AddWithValue("$chapter", chapter);
        command.Parameters.AddWithValue("$owner", owner);
        if (FindChapterMapping(command) is { } canonical)
            return CanonicalChapterReleases(command, canonical, published);
        command.CommandText = "WITH covered AS (" + ScopedGroupCoverage(published) + """
            )
            SELECT f.content_id, MIN(f.relative_path), f.extension, p.page_index, COALESCE(p.page_count, content.archive_page_count), 0,
                f.content_id = COALESCE(preferred.content_id, local.content_id, (
            """ + " " + RelatedPreference + $$"""
                ), '') AS preferred_release
            FROM covered c JOIN library_file f ON f.content_id = c.content_id
            JOIN library_root r ON r.id = f.root_id JOIN library_content content ON content.id = f.content_id
            LEFT JOIN reading_progress p ON p.content_id = f.content_id AND p.owner_id = $owner
                AND {{ReadingActivity("p")}}
            LEFT JOIN preferred_chapter_release preferred ON preferred.owner_id = $owner AND preferred.work_key = $work
                AND preferred.volume = $volume AND preferred.chapter = $chapter
            LEFT JOIN preferred_chapter_release local ON local.owner_id = $owner AND local.work_key = $localWork
                AND local.volume = $volume AND local.chapter = $chapter
            WHERE c.volume = $volume AND c.chapter = $chapter AND f.root_id = $root AND
            """ + " " + GroupSeriesKeys + """
                AND r.state <> 'unavailable' AND f.extension IN ('cbz', 'zip', 'cbr', 'rar')
            """ + SeriesVisibility(published) + """

            GROUP BY f.content_id ORDER BY preferred_release DESC, MIN(f.relative_path);
            """;
        return ReadReleases(command);
    }

    public IReadOnlyList<ChapterRelease>? ReadVolumeReleases(Guid root, string series, string volume, Guid owner, bool published)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published)) return null;

        command.Parameters.AddWithValue("$volume", volume);
        command.Parameters.AddWithValue("$owner", owner);
        command.CommandText = "WITH covered AS (" + ScopedGroupCoverage(published) + "), volume_archive AS (" + GroupVolumeArchives
            + "), readable AS (" + ReadableGroupFiles + SeriesVisibility(published) + $$"""
            )
            SELECT f.content_id, MIN(f.relative_path), f.extension, p.page_index, COALESCE(p.page_count, content.archive_page_count),
                NOT EXISTS(SELECT 1 FROM covered c WHERE c.content_id = f.content_id AND c.volume = $volume),
                0
            FROM volume_archive a JOIN readable f ON f.content_id = a.content_id
            JOIN library_content content ON content.id = f.content_id
            LEFT JOIN reading_progress p ON p.content_id = f.content_id AND p.owner_id = $owner
                AND {{ReadingActivity("p")}}
            WHERE a.volume = $volume
            GROUP BY f.content_id ORDER BY MIN(f.relative_path);
            """;
        return ReadReleases(command);
    }

    public bool SaveChapterCompletion(Guid root, string series, string volume, string chapter, Guid owner, bool completed, bool published) =>
        SaveChapterCompletions(root, series, [new(volume, chapter)], owner, completed, published);

    public bool SaveChapterCompletions(Guid root, string series, IReadOnlyList<SeriesChapter> chapters,
        Guid owner, bool completed, bool published)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published)) return false;

        var released = ReadMetadata(command)?.TotalChapters ?? 0;
        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$chapters", JsonSerializer.Serialize(chapters));
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$completed", completed);
        command.Parameters.AddWithValue("$released", released);
        command.CommandText = "WITH covered AS (" + ScopedGroupCoverage(published) + "), verified AS (" + VerifiedChapterLabels + """
        ), targets AS (
            SELECT COALESCE(value ->> '$.Volume', '') AS volume, value ->> '$.Chapter' AS chapter FROM json_each($chapters)
        )
        INSERT INTO chapter_completion(owner_id, work_key, volume, chapter, completed)
        SELECT $owner, $work, target.volume, target.chapter, $completed FROM targets target
        WHERE EXISTS(SELECT 1 FROM covered c WHERE c.volume = target.volume AND c.chapter = target.chapter)
            OR EXISTS(SELECT 1 FROM verified v WHERE v.volume = target.volume AND v.chapter = target.chapter)
            OR (target.volume = '' AND CAST(target.chapter AS INTEGER) BETWEEN 1 AND $released
                AND CAST(CAST(target.chapter AS INTEGER) AS TEXT) = target.chapter
                AND NOT EXISTS(SELECT 1 FROM covered c WHERE c.chapter = target.chapter)
                AND NOT EXISTS(SELECT 1 FROM verified v WHERE v.chapter = target.chapter))
        ON CONFLICT(owner_id, work_key, volume, chapter) DO UPDATE SET completed = excluded.completed;
        """;
        if (command.ExecuteNonQuery() != chapters.Count) return false;
        RecordChapterIdentities(database, command, GroupWorkKeys);
        var targetVolume = command.Parameters.Add("$volume", SqliteType.Text);
        var targetChapter = command.Parameters.Add("$chapter", SqliteType.Text);
        var canonicalId = command.Parameters.Add("$canonical", SqliteType.Text);
        canonicalId.Value = DBNull.Value;
        foreach (var chapter in chapters)
        {
            targetVolume.Value = chapter.Volume ?? "";
            targetChapter.Value = chapter.Chapter;
            if (FindChapterMapping(command) is not { } canonical) continue;
            canonicalId.Value = canonical;
            command.CommandText = """
                INSERT INTO chapter_completion(owner_id, work_key, volume, chapter, completed)
                SELECT $owner, chapter.work_key, chapter.volume, chapter.label, $completed
                FROM canonical_chapter chapter LEFT JOIN canonical_chapter_mapping mapping ON mapping.source_id = chapter.id
                WHERE chapter.source = '' AND COALESCE(mapping.target_id, chapter.id) = $canonical
                    AND chapter.work_key IN (
                """ + GroupWorkKeys + """
                )
                ON CONFLICT(owner_id, work_key, volume, chapter) DO UPDATE SET completed = excluded.completed;
                """;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
        return true;
    }

    public bool SavePreferredChapterRelease(Guid root, string series, string volume, string chapter, Guid owner, string? contentId, bool published)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published)) return false;

        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$volume", volume);
        command.Parameters.AddWithValue("$chapter", chapter);
        command.Parameters.AddWithValue("$owner", owner);
        var mapped = FindChapterMapping(command);
        if (contentId is null)
        {
            command.Parameters.AddWithValue("$canonical", (object?)mapped ?? DBNull.Value);
            command.CommandText = """
                DELETE FROM preferred_chapter_release WHERE owner_id = $owner AND work_key IN (
                """ + " " + GroupWorkKeys + """
                ) AND (volume = $volume AND chapter = $chapter OR EXISTS(
                    SELECT 1 FROM canonical_chapter reference
                    LEFT JOIN canonical_chapter_mapping mapping ON mapping.source_id = reference.id
                    WHERE reference.source = '' AND reference.work_key = preferred_chapter_release.work_key
                        AND reference.volume = preferred_chapter_release.volume AND reference.label = preferred_chapter_release.chapter
                        AND COALESCE(mapping.target_id, reference.id) = $canonical));
                """;
            command.ExecuteNonQuery();
            transaction.Commit();
            return true;
        }

        var mappedRelease = mapped is not null && CanonicalChapterReleases(command, mapped, published).Any(file => file.ContentId == contentId);
        command.Parameters.AddWithValue("$mappedRelease", mappedRelease);
        command.Parameters.AddWithValue("$content", contentId);
        command.CommandText = "WITH covered AS (" + ScopedGroupCoverage(published) + """
            )
            INSERT INTO preferred_chapter_release(owner_id, work_key, volume, chapter, content_id)
            SELECT $owner, $work, $volume, $chapter, $content
            WHERE $mappedRelease OR EXISTS(SELECT 1 FROM covered c JOIN library_file f ON f.content_id = c.content_id
                WHERE c.content_id = $content AND c.volume = $volume AND c.chapter = $chapter
                    AND f.root_id = $root AND
            """ + " " + GroupSeriesKeys + """
             AND f.extension IN ('cbz', 'zip', 'cbr', 'rar')
            """ + SeriesVisibility(published) + """
                )
            ON CONFLICT(owner_id, work_key, volume, chapter) DO UPDATE SET content_id = excluded.content_id;
            """;
        var saved = command.ExecuteNonQuery() == 1;
        if (saved) RecordChapterIdentities(database, command, GroupWorkKeys);
        transaction.Commit();
        return saved;
    }

    public IReadOnlyList<EditionVolume>? ReadEditionVolumes(Guid root, string series, bool published)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published)) return null;

        AddWorkKey(command, root);
        command.CommandText = "WITH covered AS (" + ScopedGroupCoverage(published) + """
            )
            SELECT m.id, m.edition, m.volume, m.chapters,
                (SELECT json_group_array(content_id) FROM edition_volume_release e WHERE e.manifest_id = m.id),
                (SELECT json_group_array(chapter) FROM (
                    SELECT DISTINCT c.chapter FROM covered c
                    JOIN edition_volume_release e ON e.content_id = c.content_id AND e.manifest_id = m.id
                    WHERE c.volume = m.volume)),
                EXISTS(SELECT 1 FROM edition_volume_release e JOIN library_file f ON f.content_id = e.content_id
                    WHERE e.manifest_id = m.id AND f.root_id = $root AND
            """ + " " + GroupSeriesKeys + SeriesVisibility(published) + """

                        AND NOT EXISTS(SELECT 1 FROM covered c WHERE c.content_id = e.content_id AND c.volume = m.volume))
            FROM edition_volume_manifest m WHERE m.work_key IN (
            """ + " " + GroupWorkKeys + """
            )
            ORDER BY CAST(m.volume AS REAL), m.edition, m.id;
            """;
        using var rows = command.ExecuteReader();
        var volumes = new List<EditionVolume>();
        while (rows.Read())
        {
            var chapters = JsonSerializer.Deserialize<string[]>(rows.GetString(3))!;
            var ids = JsonSerializer.Deserialize<string[]>(rows.GetString(4))!;
            var available = JsonSerializer.Deserialize<string[]>(rows.GetString(5))!.Intersect(chapters, StringComparer.Ordinal)
                .OrderBy(Numeric).ToArray();
            var state = available.Length == chapters.Length ? "complete"
                : ids.Length == 0 || rows.GetBoolean(6) ? "unknown" : available.Length == 0 ? "missing" : "partial";
            volumes.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), chapters, ids, available, state));
        }
        return volumes;
    }

    public IReadOnlyList<ChapterRelease>? ReadEditionCandidates(Guid root, string series, string volume, bool published)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published)) return null;

        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$volume", volume);
        command.CommandText = "WITH covered AS (" + ScopedGroupCoverage(published) + """
            )
            SELECT f.content_id, MIN(f.relative_path), f.extension, NULL, NULL,
                MAX(f.volume_hint = $volume AND f.chapter_hint IS NULL
                    AND NOT EXISTS(SELECT 1 FROM covered c WHERE c.content_id = f.content_id)),
                0
            FROM library_file_numbered f
            WHERE f.root_id = $root AND
            """ + " " + GroupSeriesKeys + """
             AND f.content_id IS NOT NULL
            """ + SeriesVisibility(published) + " AND " + GroupVolumeMatch + """

            GROUP BY f.content_id ORDER BY MIN(f.relative_path);
            """;
        return ReadReleases(command);
    }

    private static IReadOnlyList<ChapterRelease> ReadReleases(SqliteCommand command)
    {
        using var rows = command.ExecuteReader();
        var releases = new List<ChapterRelease>();
        while (rows.Read()) releases.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), ReadInt(rows, 3), ReadInt(rows, 4),
            !rows.IsDBNull(5) && rows.GetBoolean(5), rows.GetBoolean(6)));
        return releases;
    }

    public bool SaveEditionManifest(Guid root, string series, string edition, string volume, string[] chapters,
        string[] contentIds, string? fullVolume, bool published)
    {
        using var database = fullVolume is null ? OpenDatabase() : OpenCoverDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published) || GroupHasActiveDeletion(command)) return false;

        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$volume", volume);
        command.Parameters.AddWithValue("$edition", edition);
        using var membership = GroupCommand(database, transaction, root, series, published);
        var content = membership.Parameters.Add("$content", SqliteType.Text);
        foreach (var item in contentIds)
        {
            content.Value = item;
            if (!ContentInGroup(membership, published)) return false;
        }

        if (fullVolume is not null)
        {
            command.Parameters.AddWithValue("$full", fullVolume);
            command.CommandText = "WITH covered AS (" + ScopedGroupCoverage(published) + """
                )
                SELECT 1 FROM library_file_numbered f WHERE f.root_id = $root AND
                """ + " " + GroupSeriesKeys + """
                 AND f.content_id = $full
                    AND f.volume_hint = $volume AND f.chapter_hint IS NULL
                    AND NOT EXISTS(SELECT 1 FROM covered c WHERE c.content_id = $full)
                """ + SeriesVisibility(published) + """
                 LIMIT 1;
                """;
            if (command.ExecuteScalar() is null) return false;
            command.CommandText = "INSERT INTO content_chapter(content_id, volume, chapter) SELECT $full, $volume, value FROM json_each($chapters);";
            command.Parameters.AddWithValue("$chapters", JsonSerializer.Serialize(chapters));
            command.ExecuteNonQuery();
        }
        else command.Parameters.AddWithValue("$chapters", JsonSerializer.Serialize(chapters));

        command.CommandText = """
            INSERT INTO edition_volume_manifest(id, work_key, edition, volume, chapters)
            VALUES($newId, $work, $edition, $volume, $chapters)
            ON CONFLICT(work_key, edition, volume) DO UPDATE SET chapters = excluded.chapters
            RETURNING id;
            """;
        command.Parameters.AddWithValue("$newId", Guid.NewGuid().ToString("N"));
        var id = (string)command.ExecuteScalar()!;
        command.Parameters.AddWithValue("$manifest", id);
        command.Parameters.AddWithValue("$releases", JsonSerializer.Serialize(contentIds));
        command.CommandText = """
            DELETE FROM edition_volume_release WHERE manifest_id = $manifest;
            INSERT INTO edition_volume_release(manifest_id, content_id) SELECT $manifest, value FROM json_each($releases);
            """;
        command.ExecuteNonQuery();
        RecordChapterIdentities(database, command, GroupWorkKeys);
        if (fullVolume is not null) RefreshCoversForCoverage(database, transaction, [fullVolume]);
        transaction.Commit();
        return true;
    }
}
