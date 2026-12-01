namespace MangaOrganizer.Server;

internal sealed record LibraryPreferences(int CoverColumns);

internal sealed partial class LibraryStore
{
    public LibraryPreferences ReadLibraryPreferences()
    {
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.CommandText = "SELECT cover_columns FROM library_settings WHERE singleton = 1;";
        return new((int)(long)command.ExecuteScalar()!);
    }

    public void SaveLibraryPreferences(LibraryPreferences preferences)
    {
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.CommandText = "UPDATE library_settings SET cover_columns = $columns WHERE singleton = 1;";
        command.Parameters.AddWithValue("$columns", preferences.CoverColumns);
        command.ExecuteNonQuery();
    }
}
