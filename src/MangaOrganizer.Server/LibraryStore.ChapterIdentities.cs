using System.Globalization;
using Microsoft.Data.Sqlite;

namespace MangaOrganizer.Server;

internal sealed record ChapterIdentity(string Id, string Label, string Kind, string? Edition, string? Volume, string CanonicalId,
    string CanonicalLabel, string? CanonicalVolume, string? CanonicalEdition, int Releases, bool? Completed, string? PreferredContentId);
internal sealed record ChapterMapping(string? ReferenceId, string? ExpectedId, string? CanonicalId);

internal sealed partial class LibraryStore
{
    internal static void RecordChapterIdentities(SqliteConnection database, SqliteCommand command, string? workKeys = null)
    {
        database.CreateFunction<string, string>("chapter_label_kind", ChapterKind, isDeterministic: true);
        command.CommandText = """
            INSERT OR IGNORE INTO canonical_chapter(work_key, source, volume, label, kind)
            SELECT labels.work_key, labels.source, labels.volume, labels.label, chapter_label_kind(labels.label)
            FROM existing_chapter_labels labels WHERE labels.label IS NOT NULL AND labels.label <> ''
            """ + (workKeys is null ? "" : " AND labels.work_key IN (" + workKeys + ")") + """

            AND NOT EXISTS (SELECT 1 FROM canonical_chapter chapter WHERE chapter.work_key = labels.work_key
                AND chapter.source = labels.source AND chapter.volume = labels.volume AND chapter.label = labels.label);
            """;
        command.ExecuteNonQuery();
    }

    private static string ChapterKind(string label) => BookNumbers.IsNumber(label) ? "chapter" :
        label.Length > 0 && char.IsAsciiDigit(label[0]) ? "part" : "extra";

    public CatalogPage<ChapterIdentity>? ReadChapterIdentities(Guid root, string series, Guid owner, bool published, string search, int offset, int limit)
    {
        using var database = OpenDatabase();
        RegisterTitleSearch(database);
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published)) return null;
        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$search", search);
        const string where = """
             AND ($search = '' OR title_contains(c.label, $search) OR title_contains(c.source, $search) OR c.volume = $search)
            """;
        var scope = " WHERE c.work_key IN (" + GroupWorkKeys + ")" + where;
        command.CommandText = "SELECT COUNT(*) FROM canonical_chapter c" + scope;
        var total = (long)command.ExecuteScalar()!;
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        command.CommandText = """
            SELECT c.id, c.label, c.kind, NULLIF(c.source, ''), NULLIF(c.volume, ''),
                COALESCE(target.id, c.id), COALESCE(target.label, c.label),
                NULLIF(COALESCE(target.volume, c.volume), ''), NULLIF(COALESCE(target.source, c.source), ''),
                CASE WHEN c.source = '' THEN (
                    SELECT COUNT(DISTINCT release.content_id) FROM canonical_legacy_coverage release
                    WHERE release.volume = c.volume AND release.chapter = c.label AND release.work_key IN (
            """ + GroupWorkKeys + """
                    ))
                ELSE (
                    SELECT COUNT(DISTINCT release.content_id) FROM edition_volume_manifest edition
                    JOIN edition_volume_release release ON release.manifest_id = edition.id
                    JOIN content_chapter coverage ON coverage.content_id = release.content_id
                        AND coverage.volume = edition.volume AND coverage.chapter = c.label
                    WHERE edition.work_key = c.work_key AND edition.edition = c.source AND edition.volume = c.volume)
                END,
                completion.completed, preference.content_id
            FROM canonical_chapter c
            LEFT JOIN canonical_chapter_mapping mapping ON mapping.source_id = c.id
            LEFT JOIN canonical_chapter target ON target.id = mapping.target_id
            LEFT JOIN chapter_completion completion ON c.source = '' AND completion.owner_id = $owner
                AND completion.work_key = c.work_key AND completion.volume = c.volume AND completion.chapter = c.label
            LEFT JOIN preferred_chapter_release preference ON c.source = '' AND preference.owner_id = $owner
                AND preference.work_key = c.work_key AND preference.volume = c.volume AND preference.chapter = c.label
            """ + scope + """

            ORDER BY c.source <> '', c.source COLLATE NOCASE, CAST(c.volume AS REAL), c.volume,
                c.kind = 'extra', CAST(c.label AS REAL), c.label COLLATE NOCASE, c.id LIMIT $limit OFFSET $offset;
            """;
        var items = new List<ChapterIdentity>(limit);
        using var rows = command.ExecuteReader();
        while (rows.Read())
            items.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), ReadText(rows, 3), ReadText(rows, 4),
                rows.GetString(5), rows.GetString(6), ReadText(rows, 7), ReadText(rows, 8), rows.GetInt32(9),
                rows.IsDBNull(10) ? null : rows.GetBoolean(10), ReadText(rows, 11)));
        return new(total, items);
    }

    public bool SaveChapterMapping(Guid root, string series, string reference, string expected, string? target, bool published)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published)) return false;
        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$reference", reference);
        command.Parameters.AddWithValue("$expected", expected);
        command.Parameters.AddWithValue("$target", (object?)target ?? DBNull.Value);
        var scoped = " work_key IN (" + GroupWorkKeys + ") ";
        command.CommandText = """
            SELECT 1 FROM canonical_chapter c LEFT JOIN canonical_chapter_mapping mapping ON c.id = mapping.source_id
            WHERE c.id = $reference AND COALESCE(mapping.target_id, c.id) = $expected AND
            """ + scoped + """
            AND ($target IS NULL OR EXISTS(
                SELECT 1 FROM canonical_chapter destination WHERE destination.id = $target AND
            """ + scoped + """
                AND NOT EXISTS(SELECT 1 FROM canonical_chapter_mapping WHERE source_id = $target)
                AND NOT EXISTS(SELECT 1 FROM canonical_chapter_mapping WHERE target_id = $reference)
            ));
            """;
        if (command.ExecuteScalar() is null) return false;
        command.CommandText = target is null ? "DELETE FROM canonical_chapter_mapping WHERE source_id = $reference;" : """
            INSERT INTO canonical_chapter_mapping(source_id, target_id, updated_at) VALUES ($reference, $target, $now)
            ON CONFLICT(source_id) DO UPDATE SET target_id = excluded.target_id, updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }
    public IReadOnlyList<ChapterRelease>? ReadCanonicalChapterReleases(Guid root, string series, string id, Guid owner, bool published)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published)) return null;
        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$owner", owner);
        return CanonicalChapterReleases(command, id, published);
    }

    private const string CanonicalReleaseCoverage = """
        SELECT reference.canonical_id, reference.work_key, reference.volume, reference.label, coverage.content_id
        FROM references_for_chapter reference JOIN canonical_legacy_coverage coverage
            ON coverage.volume = reference.volume AND coverage.chapter = reference.label
        WHERE reference.source = '' AND coverage.work_key IN (
        """ + GroupWorkKeys + """
        )
        UNION
        SELECT reference.canonical_id, reference.work_key, reference.volume, reference.label, release.content_id
        FROM references_for_chapter reference JOIN edition_volume_manifest edition
            ON edition.work_key = reference.work_key AND edition.edition = reference.source AND edition.volume = reference.volume
        JOIN edition_volume_release release ON release.manifest_id = edition.id
        JOIN content_chapter coverage ON coverage.content_id = release.content_id
            AND coverage.volume = reference.volume AND coverage.chapter = reference.label
        """;

    private static string? FindChapterMapping(SqliteCommand command)
    {
        command.CommandText = """
            SELECT COALESCE(mapping.target_id, chapter.id) FROM canonical_chapter chapter
            LEFT JOIN canonical_chapter_mapping mapping ON mapping.source_id = chapter.id
            WHERE chapter.source = '' AND chapter.label = $chapter AND (chapter.volume = $volume OR
                chapter.volume = '' AND EXISTS(SELECT 1 FROM (
            """ + VolumeLinks + """
                ) link WHERE link.chapter = $chapter AND link.volume = $volume))
                AND chapter.work_key IN (
            """ + GroupWorkKeys + """
                ) AND (mapping.target_id IS NOT NULL OR EXISTS(
                    SELECT 1 FROM canonical_chapter_mapping child WHERE child.target_id = chapter.id))
            ORDER BY chapter.volume = $volume DESC, chapter.work_key = $work DESC, chapter.work_key LIMIT 1;
            """;
        return (string?)command.ExecuteScalar();
    }

    private static IReadOnlyList<ChapterRelease> CanonicalChapterReleases(SqliteCommand command, string id, bool published)
    {
        command.Parameters.AddWithValue("$canonical", id);
        command.CommandText = """
            WITH requested AS (
                SELECT COALESCE(mapping.target_id, chapter.id) AS id FROM canonical_chapter chapter
                LEFT JOIN canonical_chapter_mapping mapping ON mapping.source_id = chapter.id
                WHERE chapter.id = $canonical AND chapter.work_key IN (
            """ + GroupWorkKeys + """
                )
            ), references_for_chapter AS (
                SELECT chapter.*, requested.id AS canonical_id FROM canonical_chapter chapter
                LEFT JOIN canonical_chapter_mapping mapping ON mapping.source_id = chapter.id
                JOIN requested ON requested.id = COALESCE(mapping.target_id, chapter.id)
                WHERE chapter.work_key IN (
            """ + GroupWorkKeys + """
                )
            ), linked AS (
            """ + CanonicalReleaseCoverage + """
            ), readable AS (
            """ + ReadableGroupFiles + SeriesVisibility(published) + $$"""
            )
            SELECT file.content_id, MIN(file.relative_path), file.extension, progress.page_index, COALESCE(progress.page_count, content.archive_page_count), 0,
                MAX(preference.content_id IS NOT NULL) AS preferred
            FROM linked JOIN readable file USING (content_id)
            JOIN library_content content ON content.id = file.content_id
            LEFT JOIN reading_progress progress ON progress.content_id = file.content_id AND progress.owner_id = $owner
                AND {{ReadingActivity("progress")}}
            LEFT JOIN preferred_chapter_release preference ON preference.owner_id = $owner AND preference.content_id = file.content_id
                AND EXISTS(SELECT 1 FROM references_for_chapter ref WHERE ref.source = '' AND ref.work_key = preference.work_key
                    AND ref.volume = preference.volume AND ref.label = preference.chapter)
            GROUP BY file.content_id ORDER BY preferred DESC, MIN(file.relative_path);
            """;
        return ReadReleases(command);
    }
}
