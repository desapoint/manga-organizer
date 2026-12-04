using Microsoft.Data.Sqlite;
using System.Text.Json.Serialization;

namespace MangaOrganizer.Server;

internal sealed record ReaderSettings(string Direction, string Layout, string Fit, int ZoneWidth, int Zoom = 100,
    string Mode = "paged", int ReadingWidth = 800,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ReadingWidthPercent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool HideFinishTile = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ContinuousReleases = false)
{
    public bool IsValid() => Direction is "rtl" or "ltr" && Layout is "single" or "spread"
        && Fit is "page" or "width" or "height" or "original" && Zoom is >= 50 and <= 300 && ZoneWidth is >= 0 and <= 50
        && Mode is "paged" or "vertical" or "horizontal" && ReadingWidth is >= 320 and <= 1600
        && ReadingWidthPercent is null or (>= 25 and <= 100)
        && (!ContinuousReleases || Mode != "paged");
}

internal sealed record ReaderPreferences(ReaderSettings? Defaults, ReaderSettings? Series,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Profile = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReaderSettings? ProfileSettings = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProfileOrigin = null);

internal sealed partial class LibraryStore
{
    private const string ReaderSettingsColumns = "direction, layout, fit, zoom, zone_width, viewer_mode, reading_width, reading_width_percent, hide_finish_tile, continuous_releases";
    public ReaderSettings? ReadReaderDefaults(Guid owner)
    {
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.Parameters.AddWithValue("$owner", owner);
        return ReadReaderDefaults(command);
    }

    public void SaveReaderDefaults(Guid owner, ReaderSettings settings)
    {
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$work", "");
        SaveReaderSettings(command, settings);
    }

    public ReaderPreferences ReadReaderPreferences(Guid owner, ReaderSource source)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: true);
        using var command = GroupCommand(database, transaction, source.RootId, source.SeriesKey, published: true);
        command.Parameters.AddWithValue("$owner", owner);
        AddWorkKey(command, source.RootId);
        return ReadReaderPreferences(command);
    }

    private static ReaderPreferences ReadReaderPreferences(SqliteCommand command)
    {
        var defaults = ReadReaderDefaults(command);
        command.CommandText = $$"""
            SELECT {{ReaderSettingsColumns}} FROM reader_preference
            WHERE owner_id = $owner AND work_key IN (SELECT value FROM json_each($workKeys))
            ORDER BY work_key = $work DESC, work_key = $localWork DESC, updated_at DESC, work_key LIMIT 1;
            """;
        var series = ReadReaderSettings(command);
        var manual = ReadSeriesReaderProfile(command);
        var profile = manual ?? ReadDetectedProfile(command);
        if (profile is null) return new(defaults, series);
        var origin = manual is null ? "detected" : "manual";
        if (profile == "default") return new(defaults, series, profile, ProfileOrigin: origin);
        var named = ReadNamedReaderProfile(command, profile, defaults);
        return new(defaults, series, profile, named.Custom ?? named.Inherited, origin);
    }

    public ReaderPreferences SaveSeriesReaderPreferences(Guid owner, ReaderSource source, ReaderSettings? settings)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = GroupCommand(database, transaction, source.RootId, source.SeriesKey, published: true);
        command.Parameters.AddWithValue("$owner", owner);
        AddWorkKey(command, source.RootId);
        if (settings is null) ClearSeriesReaderSettings(command);
        else SaveReaderSettings(command, settings);

        var preferences = ReadReaderPreferences(command);
        transaction.Commit();
        return preferences;
    }

    private static void ClearSeriesReaderSettings(SqliteCommand command)
    {
        command.CommandText = "DELETE FROM reader_preference WHERE owner_id = $owner AND work_key IN (SELECT value FROM json_each($workKeys));";
        command.ExecuteNonQuery();
    }

    private static ReaderSettings? ReadReaderDefaults(SqliteCommand command)
    {
        command.CommandText = $"SELECT {ReaderSettingsColumns} FROM reader_preference WHERE owner_id = $owner AND work_key = '';";
        return ReadReaderSettings(command);
    }

    private static ReaderSettings? ReadReaderSettings(SqliteCommand command)
    {
        using var row = command.ExecuteReader();
        return row.Read() ? new(row.GetString(0), row.GetString(1), row.GetString(2), row.GetInt32(4), row.GetInt32(3),
            row.GetString(5), row.GetInt32(6), ReadInt(row, 7), row.GetBoolean(8), row.GetBoolean(9)) : null;
    }

    private static void SaveReaderSettings(SqliteCommand command, ReaderSettings settings)
    {
        command.Parameters.AddWithValue("$direction", settings.Direction);
        command.Parameters.AddWithValue("$layout", settings.Layout);
        command.Parameters.AddWithValue("$fit", settings.Fit);
        command.Parameters.AddWithValue("$zoom", settings.Zoom);
        command.Parameters.AddWithValue("$zone", settings.ZoneWidth);
        command.Parameters.AddWithValue("$mode", settings.Mode);
        command.Parameters.AddWithValue("$width", settings.ReadingWidth);
        command.Parameters.AddWithValue("$widthPercent", (object?)settings.ReadingWidthPercent ?? DBNull.Value);
        command.Parameters.AddWithValue("$hideFinishTile", settings.HideFinishTile);
        command.Parameters.AddWithValue("$continuous", settings.ContinuousReleases);
        command.CommandText = """
            INSERT INTO reader_preference(owner_id, work_key, direction, layout, fit, zoom, zone_width, viewer_mode,
                reading_width, reading_width_percent, hide_finish_tile, continuous_releases)
            VALUES($owner, $work, $direction, $layout, $fit, $zoom, $zone, $mode, $width, $widthPercent, $hideFinishTile, $continuous)
            ON CONFLICT(owner_id, work_key) DO UPDATE SET direction = excluded.direction, layout = excluded.layout,
                fit = excluded.fit, zoom = excluded.zoom, zone_width = excluded.zone_width,
                viewer_mode = excluded.viewer_mode, reading_width = excluded.reading_width,
                reading_width_percent = excluded.reading_width_percent, hide_finish_tile = excluded.hide_finish_tile,
                continuous_releases = excluded.continuous_releases, updated_at = CURRENT_TIMESTAMP;
            """;
        command.ExecuteNonQuery();
    }
}
