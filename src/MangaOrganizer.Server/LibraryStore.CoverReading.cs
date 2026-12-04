using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MangaOrganizer.Server;

internal sealed partial class LibraryStore
{
    private readonly record struct CoverReadingGroup(Guid RootId, string SeriesKey, int Chapters, int Volumes, bool Started,
        string MemberKeys, string? PublicationStatus);

    private static string CoverReadingFields => $$"""
        candidate.total_chapters, candidate.total_volumes, {{SeriesStarted}},
        (SELECT json_group_array(member.series_key ORDER BY member.series_key)
            FROM published_members member
            WHERE member.root_id = candidate.root_id AND member.library_key = candidate.series_key), candidate.status
        """;

    private static CoverReadingGroup ReadCoverReadingGroup(SqliteDataReader rows, int fields) =>
        new(rows.GetGuid(0), rows.GetString(1), ReadInt(rows, fields) ?? 0, ReadInt(rows, fields + 1) ?? 0,
            rows.GetBoolean(fields + 2), rows.GetString(fields + 3), ReadText(rows, fields + 4));

    private const string CoverReadingFilter = """
         AND lower(candidate.root_id) || '/' || candidate.series_key IN (SELECT value FROM json_each($readingMatches))
        """;

    private static Dictionary<(Guid RootId, string SeriesKey), CoverReadingProgress>? BindCoverReadingFilter(
        SqliteCommand command, string query, string filter, string? reading, Guid? owner)
    {
        if (reading is not ("reading" or "waiting" or "completed") || owner is null) return null;

        command.CommandText = query + " SELECT candidate.root_id, candidate.series_key, " + CoverReadingFields + filter;
        var groups = new List<CoverReadingGroup>();
        using (var rows = command.ExecuteReader())
        {
            while (rows.Read()) groups.Add(ReadCoverReadingGroup(rows, 2));
        }

        var matches = new Dictionary<(Guid RootId, string SeriesKey), CoverReadingProgress>();
        foreach (var group in groups)
        {
            var progress = ReadCoverProgress(command, group, owner.Value);
            if (progress.Status == reading) matches.Add((group.RootId, group.SeriesKey), progress);
        }
        command.Parameters.AddWithValue("$readingMatches", JsonSerializer.Serialize(matches.Keys.Select(key => $"{key.RootId:D}/{key.SeriesKey}")));
        return matches;
    }

    private static CoverReadingProgress ReadCoverProgress(SqliteCommand listing, CoverReadingGroup group, Guid owner)
    {
        using var command = listing.Connection!.CreateCommand();
        command.Transaction = listing.Transaction;
        command.Parameters.AddWithValue("$root", group.RootId);
        command.Parameters.AddWithValue("$series", group.SeriesKey);
        command.Parameters.AddWithValue("$seriesKeys", group.MemberKeys);
        command.Parameters.AddWithValue("$owner", owner);
        return ReadCoverProgress(command, group.RootId, group.Chapters, group.Volumes, group.Started, group.PublicationStatus);
    }

    private static CoverReadingProgress ReadCoverProgress(SqliteCommand command, Guid root, int totalChapters,
        int totalVolumes, bool started, string? publicationStatus)
    {
        var view = ReadDefaultInventoryView(command, totalChapters, totalVolumes);
        string? unit = view == "files" ? null : view;
        long? releasedChaptersRead = null;
        (long Read, long Total) counts = view switch
        {
            "chapters" when !started && totalChapters > 0 => (0, totalChapters),
            "chapters" => ReadChapterProgress(command, root, totalChapters, out releasedChaptersRead),
            "volumes" when !started && totalVolumes > 0 => (0, totalVolumes),
            "volumes" => ReadVolumeProgress(command, root, totalChapters, totalVolumes),
            _ when started => ReadFileProgress(command),
            _ => (0, 0),
        };
        if (started && view != "chapters" && (totalChapters > 0 || counts.Read == 0))
        {
            var chapters = ReadChapterProgress(command, root, totalChapters, out releasedChaptersRead);
            if (totalChapters > 0 && chapters.Read == totalChapters || counts.Read == 0 && chapters.Read > 0)
            {
                unit = "chapters";
                counts = chapters;
            }
        }

        var continuing = publicationStatus?.Trim().Replace(' ', '_').ToUpperInvariant()
            is "RELEASING" or "CURRENTLY_RELEASING" or "ONGOING" or "CONTINUING" or "HIATUS";
        var caughtUp = started && continuing && (releasedChaptersRead is { } read
            ? read == totalChapters
            : ReadLocalReleasesComplete(command, root, totalChapters));
        var readAll = counts.Total > 0 && counts.Read == counts.Total;
        var status = !started ? "unstarted" : continuing
            ? caughtUp ? "waiting" : "reading"
            : readAll ? "completed" : "reading";
        return new(status, unit, counts.Read, counts.Total);
    }

    private static void BindCoverChapterCatalog(SqliteCommand command, Guid root, int released)
    {
        if (!command.Parameters.Contains("$released"))
        {
            AddWorkKey(command, root);
            command.Parameters.AddWithValue("$released", released);
        }
    }

    private static (long Read, long Total) ReadChapterProgress(SqliteCommand command, Guid root, int released, out long? releasedChaptersRead)
    {
        BindCoverChapterCatalog(command, root, released);
        command.CommandText = ChapterCatalog(true, progressOnly: true, includeManualCompletion: true) + """
            , numbered_chapters AS (
                SELECT DISTINCT CAST(chapter AS INTEGER) AS number,
                    COALESCE(canonical_id, json_array(volume, chapter)) AS chapter_identity, completed
                FROM catalog
                WHERE CAST(CAST(chapter AS INTEGER) AS TEXT) = chapter
                    AND CAST(chapter AS INTEGER) > 0
                    AND (NOT missing OR manual_completed IS NOT NULL)
            )
            SELECT CASE WHEN $released > 0 THEN (
                    SELECT COUNT(DISTINCT number) FROM numbered_chapters WHERE number <= $released AND completed)
                    ELSE COUNT(DISTINCT CASE WHEN completed THEN COALESCE(canonical_id, json_array(volume, chapter)) END) END,
                COUNT(DISTINCT COALESCE(canonical_id, json_array(volume, chapter))),
                CASE WHEN $released > 0 THEN (
                    SELECT COUNT(*) > 0 AND MAX(number) <= $released AND COUNT(*) = COUNT(DISTINCT number) FROM numbered_chapters)
                    ELSE 0 END
            FROM catalog;
            """;
        using var rows = command.ExecuteReader();
        rows.Read();
        var read = rows.GetInt64(0);
        releasedChaptersRead = rows.GetBoolean(2) ? read : null;
        return (read, released > 0 ? released : rows.GetInt64(1));
    }

    private static bool ReadLocalReleasesComplete(SqliteCommand command, Guid root, int released)
    {
        BindCoverChapterCatalog(command, root, released);
        command.CommandText = ChapterCatalog(true, progressOnly: true, includeManualCompletion: true) + $$"""
            , covered AS (SELECT * FROM coverage),
            archives_by_volume AS ({{GroupVolumeArchives}}), local_files AS (
                SELECT DISTINCT f.content_id FROM library_file f
                WHERE f.root_id = $root AND {{GroupSeriesKeys}}{{SeriesVisibility(true)}}
            )
            SELECT EXISTS (SELECT 1 FROM local_files) AND NOT EXISTS (
                SELECT 1 FROM local_files file
                LEFT JOIN reading_progress progress ON progress.content_id = file.content_id AND progress.owner_id = $owner
                WHERE (NOT COALESCE((
                    SELECT MIN(COALESCE(mark.completed, progress.completed, 0))
                    FROM archives_by_volume archive LEFT JOIN volume_marks mark USING(volume)
                    WHERE archive.content_id = file.content_id
                ), progress.completed, 0) AND NOT EXISTS(SELECT 1 FROM coverage c WHERE c.content_id = file.content_id))
                    OR EXISTS (
                        SELECT 1 FROM coverage c JOIN catalog chapter ON chapter.volume = c.volume AND chapter.chapter = c.chapter
                        WHERE c.content_id = file.content_id AND NOT COALESCE(chapter.manual_completed, progress.completed, 0))
            );
            """;
        return (long)command.ExecuteScalar()! != 0;
    }

    private static (long, long) ReadVolumeProgress(SqliteCommand command, Guid root, int totalChapters, int totalVolumes)
    {
        BindCoverChapterCatalog(command, root, totalChapters);
        command.CommandText = VolumeStatusCatalog(true, progressOnly: true) + """
            SELECT COALESCE(SUM(completed), 0), COUNT(*)
            FROM volume_status WHERE $totalVolumes = 0 OR CAST(CAST(volume AS INTEGER) AS TEXT) = volume
                AND CAST(volume AS INTEGER) BETWEEN 1 AND $totalVolumes;
            """;
        using var rows = command.ExecuteReader();
        rows.Read();
        return (rows.GetInt64(0), totalVolumes > 0 ? totalVolumes : rows.GetInt64(1));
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
