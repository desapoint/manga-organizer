using Microsoft.Data.Sqlite;

namespace MangaOrganizer.Server;

internal sealed record LinkedMetadata(string Id, string Revision, SeriesMetadata Metadata);

internal sealed partial class LibraryStore
{
    public (string? Title, LinkedMetadata? Linked) ReadLibraryMetadata(Guid root, string key)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, root, key, published: true);
        var title = ReadPublishedGroupTitle(command);
        var linked = title is not null ? ReadLinkedMetadata(command) : null;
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

    private static LinkedMetadata? ReadLinkedMetadata(SqliteCommand command)
    {
        command.CommandText = "SELECT id, updated_at FROM series_metadata WHERE id = " + MetadataIdForGroup;
        string id, revision;
        using (var rows = command.ExecuteReader())
        {
            if (!rows.Read()) return null;
            id = rows.GetString(0);
            revision = rows.GetString(1);
        }
        return ReadMetadata(command) is { } metadata ? new(id, revision, metadata) : null;
    }

    public bool ApplyMetadataRefresh(Guid root, string key, LinkedMetadata expected, SeriesMetadata updated)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = GroupCommand(database, transaction, root, key, published: true);
        var current = GroupExists(command, published: true) ? ReadLinkedMetadata(command) : null;
        if (current is null || current.Id != expected.Id || current.Revision != expected.Revision ||
            current.Metadata.ProviderId != expected.Metadata.ProviderId || GroupHasActiveIntakeTransfer(command) ||
            GroupHasActiveDeletion(command)) return false;

        var clearManualTags = current.Metadata.ManualTags is not null && updated.ManualTags is null;
        var metadata = updated with
        {
            ManualAuthor = current.Metadata.ManualAuthor is not null && updated.ManualAuthor is null ? "" : updated.ManualAuthor,
            ManualArtist = current.Metadata.ManualArtist is not null && updated.ManualArtist is null ? "" : updated.ManualArtist,
        };
        WriteMetadata(command, metadata, attachFiles: false, useProviderTags: clearManualTags);
        AddWorkKey(command, root);
        RecordChapterIdentities(database, command, GroupWorkKeys);
        transaction.Commit();
        return true;
    }
}
