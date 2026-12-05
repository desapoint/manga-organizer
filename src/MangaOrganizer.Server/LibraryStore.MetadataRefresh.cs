using Microsoft.Data.Sqlite;

namespace MangaOrganizer.Server;

internal sealed record LinkedMetadata(string Id, string Revision, SeriesMetadata Metadata, MetadataCoverSnapshot Cover,
    ReaderDetectionSource[] Archives);

internal sealed partial class LibraryStore
{
    public (string? Title, LinkedMetadata? Linked) ReadLibraryMetadata(Guid root, string key, bool readArchives)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, root, key, published: true);
        var title = ReadPublishedGroupTitle(command);
        var linked = title is not null ? ReadLinkedMetadata(command, readArchives) : null;
        return (linked?.Metadata.Title ?? title, linked);
    }

    private static string? ReadPublishedGroupTitle(SqliteCommand command)
    {
        command.CommandText = """
            SELECT COALESCE(f.series_title, f.relative_path) FROM library_file f JOIN library_folder folder ON folder.root_id = f.root_id
            WHERE f.root_id = $root AND f.series_key = $series
            """ + SeriesVisibility(true) + " ORDER BY f.relative_path LIMIT 1;";
        return command.ExecuteScalar() as string;
    }

    private static LinkedMetadata? ReadLinkedMetadata(SqliteCommand command, bool readArchives)
    {
        command.CommandText = $$"""
            SELECT m.id, m.updated_at, preference.revision, preference.label,
                preference.series_id IS NOT NULL OR EXISTS(SELECT 1 FROM library_series_cover f
                    WHERE f.root_id = $root AND {{GroupSeriesKeys}})
            FROM series_metadata m LEFT JOIN series_cover_preference preference ON preference.series_id = m.id
            WHERE m.id = ({{MetadataIdForGroup}});
            """;
        string id, revision;
        MetadataCoverSnapshot cover;
        using (var rows = command.ExecuteReader())
        {
            if (!rows.Read()) return null;
            id = rows.GetString(0);
            revision = rows.GetString(1);
            cover = new(ReadText(rows, 2), ReadText(rows, 3), rows.GetBoolean(4));
        }
        if (ReadMetadata(command) is not { } metadata) return null;
        return new(id, revision, metadata, cover, readArchives ? ReadMetadataArchives(command) : []);
    }

    private static ReaderDetectionSource[] ReadMetadataArchives(SqliteCommand command)
    {
        command.CommandText = $$"""
            SELECT folder.path, f.relative_path, f.size, f.modified_at
            FROM library_file f JOIN library_folder folder ON folder.root_id = f.root_id
            WHERE f.root_id = $root AND {{GroupSeriesKeys}} AND f.extension IN ('cbz','zip','cbr','rar')
            {{SeriesVisibility(true)}} ORDER BY f.relative_path LIMIT 5;
            """;
        var archives = new List<ReaderDetectionSource>();
        using var rows = command.ExecuteReader();
        while (rows.Read()) archives.Add(new(rows.GetString(0), rows.GetString(1), rows.GetInt64(2), rows.GetDateTimeOffset(3)));
        return archives.ToArray();
    }

    public bool ApplyMetadataRefresh(Guid root, string key, LinkedMetadata expected, SeriesMetadata updated,
        bool replaceTags, SeriesCoverPicture? artwork, bool usesArchives)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = GroupCommand(database, transaction, root, key, published: true);
        var current = GroupExists(command, published: true) ? ReadLinkedMetadata(command, usesArchives) : null;
        if (current is null || current.Id != expected.Id || current.Revision != expected.Revision ||
            artwork is not null && current.Cover != expected.Cover || usesArchives && !current.Archives.SequenceEqual(expected.Archives) ||
            GroupHasActiveIntakeTransfer(command) || GroupHasActiveDeletion(command)) return false;
        if (updated.ProviderId != current.Metadata.ProviderId && updated.ProviderId is { } provider &&
            FindProviderSeriesId(command, provider) is { } owner && owner != current.Id) return false;

        WriteMetadata(command, updated, attachFiles: false, useProviderTags: replaceTags);
        if (artwork is not null) WriteCoverPreference(command, current.Id, artwork, updated.FieldOrigins?.GetValueOrDefault("cover"));
        AddWorkKey(command, root);
        RecordChapterIdentities(database, command, GroupWorkKeys);
        transaction.Commit();
        return true;
    }
}
