using System.Text.Json;

namespace MangaOrganizer.Server;

internal sealed record IntakeRule(string Field, string Value, Guid Destination);

internal sealed partial class LibraryStore
{
    private const string IntakeDestination = """
        COALESCE((
            SELECT rule.destination FROM library_intake_rule rule
            LEFT JOIN release_tag release ON release.content_id = f.content_id
            LEFT JOIN content_metadata link ON link.content_id = f.content_id
            LEFT JOIN series_metadata metadata ON metadata.id = link.metadata_id
            WHERE rule.root_id = f.root_id AND
                (CASE rule.field
                    WHEN 'language' THEN release.language = rule.value COLLATE NOCASE
                        OR substr(release.language, 1, length(rule.value) + 1) = (rule.value || '-') COLLATE NOCASE
                    WHEN 'edition' THEN release.edition_name = rule.value COLLATE NOCASE
                    WHEN 'series' THEN metadata.title = rule.value COLLATE NOCASE
                    WHEN 'tag' THEN EXISTS (
                        SELECT 1 FROM json_each(COALESCE(metadata.manual_tags, metadata.provider_details -> '$.Tags')) tag
                        WHERE json_extract(tag.value, '$.Name') = rule.value COLLATE NOCASE)
                END)
            ORDER BY rule.priority LIMIT 1
        ), (SELECT route.target_root FROM library_intake_target route WHERE route.source_root = f.root_id))
        """;

    public IntakeRule[] ReadIntakeRules(Guid root)
    {
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.Parameters.AddWithValue("$root", root);
        command.CommandText = "SELECT field, value, destination FROM library_intake_rule WHERE root_id = $root ORDER BY priority;";
        using var rows = command.ExecuteReader();
        var result = new List<IntakeRule>();
        while (rows.Read()) result.Add(new(rows.GetString(0), rows.GetString(1), rows.GetGuid(2)));
        return result.ToArray();
    }

    public bool SaveIntakeRules(Guid root, IntakeRule[] rules)
    {
        using var database = OpenDatabase();
        using var transaction = database.BeginTransaction(deferred: false);
        using var command = database.CreateCommand();
        command.Transaction = transaction;
        if (!CanChangeFolder(command, root)) return false;
        command.CommandText = "SELECT 1 FROM library_folder WHERE root_id = $id AND kind IN ('import', 'both');";
        if (command.ExecuteScalar() is null) return false;
        command.Parameters.AddWithValue("$rules", JsonSerializer.Serialize(rules));
        command.CommandText = """
            SELECT COUNT(*) FROM json_each($rules) rule
            JOIN library_folder folder ON folder.root_id = upper(rule.value ->> '$.Destination') COLLATE NOCASE
            WHERE folder.kind IN ('library', 'both');
            """;
        if ((long)command.ExecuteScalar()! != rules.Length) throw new ArgumentException("Choose a configured Library folder for each rule.");
        command.CommandText = """
            DELETE FROM library_intake_rule WHERE root_id = $id;
            INSERT INTO library_intake_rule(root_id, priority, field, value, destination)
            SELECT $id, rule.key, rule.value ->> '$.Field', rule.value ->> '$.Value', folder.root_id
            FROM json_each($rules) rule JOIN library_folder folder ON folder.root_id = (rule.value ->> '$.Destination') COLLATE NOCASE;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }
}
