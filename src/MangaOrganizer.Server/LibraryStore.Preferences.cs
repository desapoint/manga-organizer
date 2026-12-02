namespace MangaOrganizer.Server;

internal sealed record LibraryPreferences(int CoverColumns, int PageSize);
internal sealed record LibraryPreferenceChange(int? CoverColumns, int? PageSize);

internal sealed partial class LibraryStore
{
    public LibraryPreferences ReadLibraryPreferences()
    {
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.CommandText = "SELECT cover_columns, page_size FROM library_settings WHERE singleton = 1;";
        using var row = command.ExecuteReader();
        row.Read();
        return new(row.GetInt32(0), row.GetInt32(1));
    }

    public void SaveLibraryPreferences(LibraryPreferenceChange preferences)
    {
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.CommandText = """
            UPDATE library_settings SET cover_columns = COALESCE($columns, cover_columns),
                page_size = COALESCE($pageSize, page_size) WHERE singleton = 1;
            """;
        command.Parameters.AddWithValue("$columns", (object?)preferences.CoverColumns ?? DBNull.Value);
        command.Parameters.AddWithValue("$pageSize", (object?)preferences.PageSize ?? DBNull.Value);
        command.ExecuteNonQuery();
    }
}
