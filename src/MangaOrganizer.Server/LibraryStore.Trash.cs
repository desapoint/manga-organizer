namespace MangaOrganizer.Server;

internal sealed record ManagedTrashEntry(Guid Id, string State, string OriginalPath, string TrashPath, long Size,
    DateTimeOffset AddedAt, DateTimeOffset? ExpiresAt, bool Protected, long Revision);
internal sealed record TrashSettings(long Revision, bool? Protected, int? RetentionDays);

internal sealed partial class LibraryStore
{
    public CatalogPage<ManagedTrashEntry> ReadManagedTrash(int offset, int limit)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = database.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM managed_trash_entry;";
        var total = (long)command.ExecuteScalar()!;
        command.CommandText = """
            SELECT operation.id, operation.state, operation.source_base, operation.source_path, operation.target_base,
                operation.target_path, operation.size, entry.added_at, entry.expires_at, entry.protected, entry.revision
            FROM managed_trash_entry entry JOIN file_operation operation ON operation.id = entry.operation_id
            ORDER BY entry.added_at DESC, entry.operation_id LIMIT $limit OFFSET $offset;
            """;
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        var rows = new List<ManagedTrashEntry>(limit);
        using var result = command.ExecuteReader();
        while (result.Read())
        {
            rows.Add(new(result.GetGuid(0), result.GetString(1), Path.Combine(result.GetString(2), result.GetString(3)),
                Path.Combine(result.GetString(4), result.GetString(5)), result.GetInt64(6), result.GetDateTimeOffset(7),
                result.IsDBNull(8) ? null : result.GetDateTimeOffset(8), result.GetBoolean(9), result.GetInt64(10)));
        }
        return new(total, rows);
    }

    public bool IsManagedTrash(Guid id)
    {
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.CommandText = "SELECT 1 FROM managed_trash_entry WHERE operation_id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is not null;
    }

    public bool UpdateManagedTrash(Guid id, TrashSettings settings)
    {
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.CommandText = """
            UPDATE managed_trash_entry SET protected = COALESCE($protected, protected),
                expires_at = CASE WHEN $retentionSet THEN $expires ELSE expires_at END, revision = revision + 1
            WHERE operation_id = $id AND revision = $revision
                AND EXISTS(SELECT 1 FROM file_operation WHERE id = $id AND state = 'completed');
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$revision", settings.Revision);
        command.Parameters.AddWithValue("$protected", (object?)settings.Protected ?? DBNull.Value);
        command.Parameters.AddWithValue("$retentionSet", settings.RetentionDays.HasValue);
        command.Parameters.AddWithValue("$expires", settings.RetentionDays is > 0 ? DateTimeOffset.UtcNow.AddDays(settings.RetentionDays.Value) : DBNull.Value);
        return command.ExecuteNonQuery() == 1;
    }
}
