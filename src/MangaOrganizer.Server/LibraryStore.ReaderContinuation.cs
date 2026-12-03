using System.Text.Json;

namespace MangaOrganizer.Server;

internal sealed record ReaderContinuation(string ContentId, string FileId, Guid RootId, string SeriesKey,
    string? Volume, string? Chapter, bool VolumeArchive);

internal sealed partial class LibraryStore
{
    private sealed record ReaderRange(ReaderContinuation Release, decimal? FirstVolume, decimal? LastVolume,
        decimal? FirstChapter, decimal? LastChapter, bool Preferred);

    public IReadOnlyList<ReaderContinuation> ReadContinuations(ReaderSource source, string contentId, Guid owner, bool published)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, source.RootId, source.SeriesKey, published);
        AddWorkKey(command, source.RootId);
        command.Parameters.AddWithValue("$owner", owner);
        command.CommandText = "WITH covered AS MATERIALIZED (" + ScopedGroupCoverage(published) + $$"""
            ), archives AS ({{GroupVolumeArchives}}),
            reviewed AS (
                SELECT r.content_id, m.volume, m.chapters
                FROM edition_volume_release r JOIN edition_volume_manifest m ON m.id = r.manifest_id
                JOIN archives a ON a.content_id = r.content_id AND a.volume = m.volume
                WHERE m.work_key IN ({{GroupWorkKeys}})
                    AND NOT EXISTS (SELECT 1 FROM covered c WHERE c.content_id = r.content_id)
                GROUP BY r.content_id, m.volume HAVING COUNT(DISTINCT m.chapters) = 1
            ), chapters AS (
                SELECT content_id, volume, chapter FROM covered
                UNION SELECT r.content_id, r.volume, label.value FROM reviewed r, json_each(r.chapters) label
            ), known_volumes AS (
                SELECT content_id, volume FROM archives
                UNION SELECT content_id, volume FROM chapters WHERE volume <> ''
            )
            SELECT f.content_id, f.id, f.series_key,
                (SELECT json_group_array(volume) FROM known_volumes v WHERE v.content_id = f.content_id),
                (SELECT json_group_array(chapter) FROM chapters c WHERE c.content_id = f.content_id),
                EXISTS(SELECT 1 FROM archives a WHERE a.content_id = f.content_id),
                EXISTS(SELECT 1 FROM preferred_chapter_release p JOIN chapters c ON c.volume = p.volume AND c.chapter = p.chapter
                    WHERE p.owner_id = $owner AND p.content_id = f.content_id AND c.content_id = f.content_id
                        AND p.work_key IN ({{GroupWorkKeys}}))
            FROM library_file f JOIN library_root r ON r.id = f.root_id
            WHERE f.root_id = $root AND {{GroupSeriesKeys}} AND r.state <> 'unavailable'
                AND f.content_id IS NOT NULL AND f.extension IN ('cbz', 'zip', 'cbr', 'rar'){{SeriesVisibility(published)}}
            ORDER BY f.relative_path, f.id;
            """;

        var ranges = new List<ReaderRange>();
        using (var rows = command.ExecuteReader())
        {
            while (rows.Read())
            {
                var volumes = JsonSerializer.Deserialize<string[]>(rows.GetString(3))!;
                var chapters = JsonSerializer.Deserialize<string[]>(rows.GetString(4))!;
                var volumeArchive = rows.GetBoolean(5) || chapters.Length > 1;
                var release = new ReaderContinuation(rows.GetString(0), rows.GetString(1), source.RootId, rows.GetString(2),
                    volumes is [var volume] ? volume : null, !volumeArchive && chapters is [var chapter] ? chapter : null, volumeArchive);
                var numbers = chapters.Select(CoverOrder.Parse).Where(number => number.HasValue).Order().ToArray();
                // Repeated chapter numbering across volumes cannot establish an absolute range.
                if (numbers.Length != numbers.Distinct().Count()) numbers = [];
                ranges.Add(new(release, volumes.Select(CoverOrder.Parse).Min(), volumes.Select(CoverOrder.Parse).Max(),
                    numbers.FirstOrDefault(), numbers.LastOrDefault(), rows.GetBoolean(6)));
            }
        }

        var current = ranges.Find(range => range.Release.FileId == source.FileId);
        if (current is null) return [];
        return ranges.Where(candidate => candidate.Release.ContentId != contentId && Follows(current, candidate))
            .OrderByDescending(candidate => candidate.Release.VolumeArchive == current.Release.VolumeArchive)
            .ThenBy(candidate => candidate.FirstChapter ?? decimal.MaxValue)
            .ThenBy(candidate => candidate.FirstVolume ?? decimal.MaxValue)
            .ThenByDescending(candidate => !candidate.Release.VolumeArchive && candidate.Preferred)
            .Select(candidate => candidate.Release).ToArray();
    }

    private static bool Follows(ReaderRange current, ReaderRange candidate)
    {
        var volumeFollows = Consecutive(current.LastVolume, candidate.FirstVolume);
        if (current.LastVolume.HasValue && candidate.FirstVolume.HasValue && !volumeFollows && current.LastVolume != candidate.FirstVolume)
            return false;
        if (current.LastChapter.HasValue && candidate.FirstChapter.HasValue)
            return Consecutive(current.LastChapter, candidate.FirstChapter);
        return current.Release.VolumeArchive && candidate.Release.VolumeArchive && volumeFollows;
    }

    private static bool Consecutive(decimal? current, decimal? next) =>
        current is { } previous && next is { } following && following > previous && following <= decimal.Floor(previous) + 1;
}
