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
        command.Parameters.AddWithValue("$provider", progress.ProviderId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var now = DateTimeOffset.UtcNow;
        command.Parameters.AddWithValue("$now", now);
        var origin = MetadataRefreshPlan.AniList(progress.ProviderId, now);
        var origins = new Dictionary<string, MetadataFieldOrigin>();
        if (progress.Status is not null) origins["status"] = origin;
        if (progress.TotalChapters is not null) origins["chapters"] = origin;
        if (progress.TotalVolumes is not null) origins["volumes"] = origin;
        command.Parameters.AddWithValue("$origins", System.Text.Json.JsonSerializer.Serialize(origins));
        command.CommandText = $$"""
            UPDATE series_metadata SET status = COALESCE($status, status),
                total_chapters = COALESCE($chapters, total_chapters), total_volumes = COALESCE($volumes, total_volumes),
                updated_at = $now, field_origins = json_patch(COALESCE(field_origins, '{}'), $origins)
            WHERE id = ({{MetadataIdForGroup}}) AND EXISTS(SELECT 1 FROM series_metadata_provider link
                WHERE link.series_id = series_metadata.id AND link.provider = 'anilist' AND link.external_id = $provider);
            """;
        if (command.ExecuteNonQuery() == 0) return false;

        AddWorkKey(command, root);
        RecordChapterIdentities(database, command, GroupWorkKeys);
        transaction.Commit();
        return true;
    }
}
