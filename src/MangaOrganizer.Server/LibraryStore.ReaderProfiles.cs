using Microsoft.Data.Sqlite;

namespace MangaOrganizer.Server;

internal sealed record NamedReaderProfile(ReaderSettings? Inherited, ReaderSettings? Custom);
internal sealed record SeriesReaderProfileChoice(string Profile, string? DetectedProfile);
internal sealed record ReaderProfiles(ReaderSettings? Defaults, IReadOnlyDictionary<string, NamedReaderProfile> Profiles)
{
    public static bool IsNamed(string? name) => name is "manga" or "webtoon" or "western";
}

internal sealed partial class LibraryStore
{
    private static readonly ReaderSettings WebtoonPreset = new("rtl", "single", "page", 25, Mode: "vertical", ReadingWidthPercent: 60);
    private static readonly ReaderSettings WesternComicsPreset = new("ltr", "single", "page", 25, ReadingWidthPercent: 60);

    private static string ProfilePreferenceKey(string profile) => "reader-profile/" + profile;

    public ReaderProfiles ReadReaderProfiles(Guid owner)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = database.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$owner", owner);
        var defaults = ReadReaderDefaults(command);
        return new(defaults, new Dictionary<string, NamedReaderProfile>
        {
            ["manga"] = ReadNamedReaderProfile(command, "manga", defaults),
            ["webtoon"] = ReadNamedReaderProfile(command, "webtoon", defaults),
            ["western"] = ReadNamedReaderProfile(command, "western", defaults),
        });
    }

    public void SaveNamedReaderProfile(Guid owner, string profile, ReaderSettings? settings)
    {
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$work", ProfilePreferenceKey(profile));
        if (settings is null)
        {
            command.CommandText = "DELETE FROM reader_preference WHERE owner_id = $owner AND work_key = $work;";
            command.ExecuteNonQuery();
        }
        else SaveReaderSettings(command, settings);
    }

    private static NamedReaderProfile ReadNamedReaderProfile(SqliteCommand command, string profile, ReaderSettings? defaults)
    {
        if (!command.Parameters.Contains("$profileKey")) command.Parameters.Add("$profileKey", SqliteType.Text);
        command.Parameters["$profileKey"].Value = ProfilePreferenceKey(profile);
        command.CommandText = $"SELECT {ReaderSettingsColumns} FROM reader_preference WHERE owner_id = $owner AND work_key = $profileKey;";
        var settings = ReadReaderSettings(command) ?? (profile switch
        {
            "webtoon" => WebtoonPreset,
            "western" => WesternComicsPreset,
            _ => null,
        });
        return new(defaults, settings);
    }

    public SeriesReaderProfileChoice? ReadSeriesReaderProfile(Guid root, string series, Guid owner)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, root, series, published: true);
        if (!GroupExists(command, published: true)) return null;
        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$owner", owner);
        var preferences = ReadReaderPreferences(command);
        return new(preferences.Series is not null ? "custom"
            : preferences.ProfileOrigin == "manual" ? preferences.Profile! : "automatic", ReadDetectedProfile(command));
    }

    private static string? ReadSeriesReaderProfile(SqliteCommand command)
    {
        command.CommandText = """
            SELECT profile FROM reader_series_profile WHERE owner_id = $owner AND work_key IN (SELECT value FROM json_each($workKeys))
            ORDER BY work_key = $work DESC, work_key = $localWork DESC, work_key LIMIT 1;
            """;
        return command.ExecuteScalar() as string;
    }

    public ReaderPreferences? SaveSeriesReaderProfile(Guid root, string series, Guid owner, string profile, ReaderSettings? settings)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = GroupCommand(database, transaction, root, series, published: true);
        if (!GroupExists(command, published: true)) return null;
        AddWorkKey(command, root);
        command.Parameters.AddWithValue("$owner", owner);
        if (settings is not null) SaveReaderSettings(command, settings);
        else
        {
            ClearSeriesReaderSettings(command);
            command.Parameters.AddWithValue("$profile", profile);
            command.CommandText = profile == "automatic" ? """
                DELETE FROM reader_series_profile WHERE owner_id = $owner AND work_key IN (SELECT value FROM json_each($workKeys));
                """ : """
                INSERT INTO reader_series_profile (owner_id, work_key, profile) VALUES ($owner, $work, $profile)
                ON CONFLICT(owner_id, work_key) DO UPDATE SET profile = excluded.profile;
                """;
            command.ExecuteNonQuery();
        }
        var preferences = ReadReaderPreferences(command);
        transaction.Commit();
        return preferences;
    }
}
