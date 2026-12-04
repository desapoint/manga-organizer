using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MangaOrganizer.Server;

internal sealed partial class LibraryStore
{
    // The tuple is an input alias. An ambiguous tuple has no single logical target.
    private const string ChapterStateQueries = $$"""
        chapter_refs AS MATERIALIZED (
            SELECT * FROM chapter_reference WHERE work_key IN ({{GroupWorkKeys}})
        ), edition_claims AS MATERIALIZED (
            SELECT DISTINCT ref.volume, ref.label, ref.canonical_id, asset.content_id FROM chapter_refs ref
            JOIN chapter_edition_member member ON member.reference_id = ref.id
            JOIN edition_volume_release asset ON asset.manifest_id = member.manifest_id
        ), unowned_membership AS (
            SELECT MIN(member.volume) AS volume, member.label FROM chapter_edition_member member
            JOIN chapter_refs ref ON ref.id = member.reference_id
            WHERE NOT EXISTS (SELECT 1 FROM edition_claims claim WHERE claim.label = member.label)
            GROUP BY member.label HAVING COUNT(*) = 1
        ), chapter_tuples AS MATERIALIZED (
            SELECT volume, label, MIN(canonical_id) AS canonical_id
            FROM (
                SELECT ref.volume, ref.label, ref.canonical_id FROM chapter_refs ref WHERE ref.source = '' AND (
                    NOT EXISTS (SELECT 1 FROM edition_claims claim WHERE claim.volume = ref.volume AND claim.label = ref.label)
                    OR EXISTS (SELECT 1 FROM canonical_legacy_coverage c
                        WHERE c.work_key = ref.work_key AND c.volume = ref.volume AND c.chapter = ref.label
                            AND NOT EXISTS (SELECT 1 FROM edition_claims claim WHERE claim.volume = c.volume
                                AND claim.label = c.chapter AND claim.content_id = c.content_id)))
                UNION
                SELECT volume, label, canonical_id FROM edition_claims
                UNION
                SELECT member.volume, ref.label, ref.canonical_id FROM unowned_membership member
                JOIN chapter_refs ref ON ref.label = member.label AND ref.source = '' AND ref.volume = ''
                WHERE NOT EXISTS (SELECT 1 FROM canonical_legacy_coverage c JOIN chapter_refs known
                        ON known.work_key = c.work_key AND known.source = '' AND known.volume = c.volume AND known.label = c.chapter
                    WHERE c.chapter = member.label)
                UNION
                SELECT link.volume, ref.label, ref.canonical_id FROM chapter_refs ref
                JOIN ({{VolumeLinks}}) link ON link.chapter = ref.label
                WHERE ref.volume = '' AND ref.source = ''
            ) GROUP BY volume, label HAVING COUNT(DISTINCT canonical_id) = 1
        ), legacy_chapter_state AS (
            SELECT ref.canonical_id, completion.completed, NULL AS preference FROM chapter_refs ref
            JOIN chapter_completion completion ON completion.owner_id = $owner AND completion.work_key = ref.work_key
                AND completion.volume = ref.volume AND completion.chapter = ref.label
            WHERE ref.source = ''
            UNION ALL
            SELECT ref.canonical_id, NULL, preference.content_id FROM chapter_refs ref
            JOIN preferred_chapter_release preference ON preference.owner_id = $owner AND preference.work_key = ref.work_key
                AND preference.volume = ref.volume AND preference.chapter = ref.label
            WHERE ref.source = ''
            UNION ALL
            SELECT ref.canonical_id, state.completed, CASE WHEN state.preference_set THEN COALESCE(state.preferred_content_id, '') END FROM chapter_refs ref
            JOIN canonical_chapter_state state ON state.owner_id = $owner AND state.chapter_id = ref.id
            WHERE ref.id <> ref.canonical_id
        ), inherited_chapter_state AS (
            SELECT canonical_id, CASE WHEN COUNT(DISTINCT completed) = 1 THEN MIN(completed) END AS completed,
                CASE WHEN COUNT(DISTINCT preference) = 1 THEN MIN(preference) END AS preference,
                COUNT(DISTINCT completed) > 1 AS completion_conflict,
                COUNT(DISTINCT preference) > 1 AS preference_conflict
            FROM legacy_chapter_state GROUP BY canonical_id
        ), chapter_members AS MATERIALIZED (
            SELECT canonical_id, json_group_array(id ORDER BY id) AS members FROM chapter_refs GROUP BY canonical_id
        ), state_candidates AS (
            SELECT member.canonical_id, member.members, state.completed, state.preferred_content_id,
                state.preference_set, inherited.completed AS inherited_completed, inherited.preference AS inherited_preference,
                COALESCE(state.completion_members = member.members, 0) AS reviewed_completion,
                COALESCE(state.preference_members = member.members, 0) AS reviewed_preference,
                COALESCE(inherited.completion_conflict, 0)
                    OR COALESCE(state.completed <> inherited.completed, 0) AS completion_disagrees,
                COALESCE(inherited.preference_conflict, 0)
                    OR COALESCE(state.preference_set AND COALESCE(state.preferred_content_id, '') <> inherited.preference, 0) AS preference_disagrees
            FROM chapter_members member
            LEFT JOIN canonical_chapter_state state ON state.owner_id = $owner AND state.chapter_id = member.canonical_id
            LEFT JOIN inherited_chapter_state inherited ON inherited.canonical_id = member.canonical_id
        ), chapter_state AS MATERIALIZED (
            SELECT canonical_id,
                CASE WHEN reviewed_completion OR NOT completion_disagrees THEN COALESCE(completed, inherited_completed) END AS completed,
                CASE WHEN reviewed_preference OR NOT preference_disagrees THEN
                    CASE WHEN preference_set THEN preferred_content_id ELSE NULLIF(inherited_preference, '') END END AS preference,
                NOT reviewed_completion AND completion_disagrees AS completion_conflict,
                NOT reviewed_preference AND preference_disagrees AS preference_conflict
            FROM state_candidates
        )
        """;

    private static bool SaveCanonicalChapterCompletions(SqliteCommand command, IReadOnlyCollection<string> ids) =>
        SaveCanonicalChapterCompletions(command, """
            SELECT DISTINCT ref.canonical_id FROM chapter_refs ref JOIN json_each($chapterIds) requested ON requested.value = ref.id
            """, ids);

    private static bool SaveCanonicalChapterCompletions(SqliteCommand command, string targets, IReadOnlyCollection<string>? ids = null)
    {
        if (ids is not null)
        {
            command.Parameters.AddWithValue("$chapterIds", JsonSerializer.Serialize(ids));
            command.CommandText = "WITH " + ChapterStateQueries + """
                SELECT COUNT(*) FROM chapter_refs WHERE id IN (SELECT value FROM json_each($chapterIds));
                """;
            if ((long)command.ExecuteScalar()! != ids.Count) return false;
        }

        command.CommandText = "WITH " + ChapterStateQueries + ", targets AS (" + targets + """
            )
            INSERT INTO canonical_chapter_state(owner_id, chapter_id, completed, completion_members)
                SELECT $owner, canonical_id, $completed, members FROM targets JOIN chapter_members USING(canonical_id) WHERE TRUE
            ON CONFLICT(owner_id, chapter_id) DO UPDATE SET completed = excluded.completed,
                completion_members = excluded.completion_members;
            """;
        command.ExecuteNonQuery();
        return true;
    }

    private static string? ResolveChapterTuple(SqliteCommand command)
    {
        command.CommandText = "WITH " + ChapterStateQueries + """
            SELECT canonical_id FROM chapter_tuples WHERE volume = $volume AND label = $chapter;
            """;
        return (string?)command.ExecuteScalar();
    }

    public bool SaveCanonicalChapterCompletion(Guid root, string series, string id, Guid owner, bool completed, bool published)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published)) return false;
        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$completed", completed);
        if (!SaveCanonicalChapterCompletions(command, [id])) return false;
        transaction.Commit();
        return true;
    }

    private static bool SaveCanonicalPreference(SqliteCommand command, string id, string? contentId, bool published)
    {
        if (contentId is not null && !CanonicalChapterReleases(command, id, published).Any(file => file.ContentId == contentId))
            return false;
        if (!command.Parameters.Contains("$canonical")) command.Parameters.AddWithValue("$canonical", id);
        command.Parameters.AddWithValue("$content", (object?)contentId ?? DBNull.Value);
        command.CommandText = "WITH " + ChapterStateQueries + """
            INSERT INTO canonical_chapter_state(owner_id, chapter_id, preference_set, preferred_content_id, preference_members)
                SELECT $owner, canonical_id, 1, $content, members FROM chapter_refs JOIN chapter_members USING(canonical_id)
                WHERE id = $canonical
            ON CONFLICT(owner_id, chapter_id) DO UPDATE SET preference_set = 1,
                preferred_content_id = excluded.preferred_content_id, preference_members = excluded.preference_members;
            """;
        return command.ExecuteNonQuery() == 1;
    }

    public bool SaveCanonicalChapterPreference(Guid root, string series, string id, Guid owner, string? contentId, bool published)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published)) return false;
        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$owner", owner);
        if (!SaveCanonicalPreference(command, id, contentId, published)) return false;
        transaction.Commit();
        return true;
    }
}
