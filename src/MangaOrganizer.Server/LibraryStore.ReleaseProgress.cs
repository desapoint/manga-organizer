namespace MangaOrganizer.Server;

internal sealed partial class LibraryStore
{
    public int? ReadReleaseProgressProvider(Guid root, string series, bool published)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, root, series, published);
        return GroupExists(command, published) ? ReadMetadata(command)?.ProviderId : null;
    }

    public bool SaveReleaseProgress(Guid root, string series, bool published, AniListReleaseProgress progress)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction();
        using var command = GroupCommand(database, transaction, root, series, published);
        if (!GroupExists(command, published) || GroupHasActiveIntakeTransfer(command)) return false;
        command.Parameters.AddWithValue("$status", (object?)progress.Status ?? DBNull.Value);
        command.Parameters.AddWithValue("$chapters", (object?)progress.TotalChapters ?? DBNull.Value);
        command.Parameters.AddWithValue("$volumes", (object?)progress.TotalVolumes ?? DBNull.Value);
        command.Parameters.AddWithValue("$provider", progress.ProviderId);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow);
        command.CommandText = $$"""
            UPDATE series_metadata SET status = COALESCE($status, status),
                total_chapters = COALESCE($chapters, total_chapters), total_volumes = COALESCE($volumes, total_volumes),
                updated_at = $now
            WHERE id = ({{MetadataIdForGroup}}) AND provider_id = $provider;
            """;
        if (command.ExecuteNonQuery() == 0) return false;

        AddWorkKey(command, root);
        RecordChapterIdentities(database, command, GroupWorkKeys);
        transaction.Commit();
        return true;
    }
}
