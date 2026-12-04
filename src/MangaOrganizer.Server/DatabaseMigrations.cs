using Microsoft.Data.Sqlite;

namespace MangaOrganizer.Server;

internal static class DatabaseMigrations
{
    private sealed record Migration(string Name, Action<SqliteConnection, SqliteCommand, string>? Upgrade = null);

    private static readonly Migration[] Migrations =
    [
        new("0001-foundation"),
        new("0002-content-identity", (_, command, _) => AddContentIdentity(command)),
        new("0003-folder-series", (database, command, sql) =>
        {
            LibraryStore.UpgradeFolderRoles(command, sql);
            LibraryStore.InitializeSeries(database, command);
        }),
        new("0004-cover-sources"),
        new("0005-series-metadata", (database, command, _) => LibraryStore.BackfillBookNumbers(database, command)),
        new("0006-reading-progress"),
        new("0007-managed-files"),
        new("0008-operation-artwork"),
        new("0009-anilist-details"),
        new("0010-series-collections"),
        new("0011-inferred-volume-chapters"),
        new("0012-chapter-editions"),
        new("0013-duplicate-quarantine"),
        new("0014-preferred-chapter-release"),
        new("0015-metadata-suggestions"),
        new("0016-intake-destinations"),
        new("0017-release-tags"),
        new("0018-maintenance-resets"),
        new("0019-duplicate-review-decisions"),
        new("0020-metadata-page-priority"),
        new("0021-quarantine-retained-location"),
        new("0022-import-file-splits"),
        new("0023-manual-whole-volumes"),
        new("0024-manual-series-tags"),
        new("0025-series-cover-preferences"),
        new("0026-canonical-series-identity"),
        new("0027-series-release-metadata"),
        new("0028-incremental-scan"),
        new("0029-scan-checkpoints"),
        new("0030-review-file-associations"),
        new("0031-series-alternate-titles"),
        new("0032-series-summary-markup"),
        new("0033-alternatives-and-trash"),
        new("0034-library-additions", (_, command, _) => LibraryStore.InitializeLibraryAdditions(command)),
        new("0035-intake-naming"),
        new("0036-canonical-chapters", (database, command, _) => LibraryStore.RecordLegacyChapterIdentities(database, command)),
        new("0037-archive-page-count"),
        new("0038-intake-indexed-date"),
        new("0039-library-cover-columns"),
        new("0040-jpeg-xl-page-index"),
        new("0041-folder-deletion-permission"),
        new("0042-reviewed-deletion"),
        new("0043-release-source-type"),
        new("0044-library-page-size"),
        new("0045-chapter-volume-links"),
        new("0046-volume-reading-marks"),
        new("0047-reader-preferences"),
        new("0048-continuous-reader"),
        new("0049-reader-width-percent"),
        new("0050-reader-profiles"),
        new("0051-reader-profile-detection", (_, command, _) => LibraryStore.InitializeReaderDetections(command)),
        new("0052-reader-finish-tile"),
        new("0053-update-channel"),
        new("0054-intake-review-queue"),
        new("0055-work-chapter-crosswalk", (database, command, _) => LibraryStore.RecordChapterIdentities(database, command)),
        new("0056-server-appearance"),
        new("0057-series-cover-revision"),
        new("0058-yomi-reader-token"),
    ];

    public static int Apply(string dataDirectory)
    {
        using var database = ServerStore.CreateConnection(dataDirectory);
        UpgradeBackup.RequireOrdinaryPath(database.DataSource);
        database.Open();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = database.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT name FROM sqlite_schema WHERE type = 'table' AND substr(name, 1, 7) <> 'sqlite_' ORDER BY name;
            """;
        var tables = new List<string>();
        using (var rows = command.ExecuteReader())
        {
            while (rows.Read()) tables.Add(rows.GetString(0));
        }
        var hasHistory = tables.Contains("schema_migration", StringComparer.OrdinalIgnoreCase);
        var applied = hasHistory ? ReadHistory(command) : 0;
        if (applied == Migrations.Length) return applied;
        if (tables.Count > 0)
        {
            var snapshot = UpgradeBackup.Create(dataDirectory, command, tables, applied, Migrations.Length);
            Console.WriteLine($"Verified pre-upgrade backup saved in {snapshot}");
        }
        if (!hasHistory)
        {
            command.CommandText = """
                CREATE TABLE schema_migration (
                    version INTEGER PRIMARY KEY,
                    name TEXT NOT NULL UNIQUE,
                    applied_at TEXT NOT NULL
                );
                """;
            command.ExecuteNonQuery();
        }

        for (var index = applied; index < Migrations.Length; index++)
        {
            var migration = Migrations[index];
            var sql = ReadSql(migration.Name);
            command.Parameters.Clear();
            command.CommandText = sql;
            command.ExecuteNonQuery();
            migration.Upgrade?.Invoke(database, command, sql);

            command.Parameters.Clear();
            command.CommandText = "INSERT INTO schema_migration(version, name, applied_at) VALUES ($version, $name, $appliedAt);";
            command.Parameters.AddWithValue("$version", index + 1);
            command.Parameters.AddWithValue("$name", migration.Name);
            command.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return Migrations.Length;
    }

    private static int ReadHistory(SqliteCommand command)
    {
        command.CommandText = "SELECT version, name FROM schema_migration ORDER BY version;";
        var applied = 0;
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            if (applied >= Migrations.Length || rows.GetInt64(0) != applied + 1 || rows.GetString(1) != Migrations[applied].Name)
            {
                throw new InvalidOperationException("The database migration history is incompatible with this version of Yomifold Server.");
            }
            applied++;
        }
        return applied;
    }

    private static string ReadSql(string name)
    {
        var resource = $"{typeof(DatabaseMigrations).Namespace}.Migrations.{name}.sql";
        using var stream = typeof(DatabaseMigrations).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing embedded database migration {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void AddContentIdentity(SqliteCommand command)
    {
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('library_file') WHERE name = 'content_id';";
        if ((long)command.ExecuteScalar()! == 0)
        {
            command.CommandText = "ALTER TABLE library_file ADD COLUMN content_id TEXT REFERENCES library_content(id);";
            command.ExecuteNonQuery();
        }

        command.CommandText = "CREATE INDEX IF NOT EXISTS library_file_content ON library_file(content_id, root_id);";
        command.ExecuteNonQuery();
    }
}
