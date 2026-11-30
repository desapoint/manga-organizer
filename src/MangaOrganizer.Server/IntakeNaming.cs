using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MangaOrganizer.Server;

internal static partial class IntakeNaming
{
    public const string DefaultPattern = "{group}{title}{numbering}{language}";
    private const string InvalidNameCharacters = "<>:\"/\\|?*";
    public static readonly string[] Fields =
        ["group", "title", "numbering", "volume", "chapter", "language", "edition", "color", "censorship", "year", "original"];

    public static bool ValidPattern(string? pattern) =>
        pattern is { Length: > 0 and <= 300 } && !pattern.Any(character => char.IsControl(character) || InvalidNameCharacters.Contains(character)) &&
        !Token().Replace(pattern, "").Any(character => character is '{' or '}') &&
        Token().Matches(pattern).All(token => Fields.Contains(token.Groups[1].Value)) &&
        (pattern.Contains("{title}", StringComparison.Ordinal) || pattern.Contains("{original}", StringComparison.Ordinal));

    public static string Example(string pattern) => PathFor("Northbound v03.cbz", "Northbound", 2024, "3", "24", [], false,
        pattern, new("en", "full-color", "uncensored", "Digital", "Blue Harbor", 1));

    public static string PathFor(string original, string title, int? year, string? volume, string? chapter,
        IReadOnlyList<string[]> assigned, bool oneShot, string pattern, ReleaseTags tags)
    {
        title = SafeTitle(title);
        if (title.Length == 0) return original;
        var folder = year is > 0 ? $"{title} ({year})" : title;
        var packVolumes = assigned.Select(item => item[0]).Distinct().ToArray();
        var pack = packVolumes.Length > 1 ? string.Join(" + ", assigned.GroupBy(item => item[0]).Select(part =>
            string.Join(' ', new[] { part.Key.Length > 0 ? "Vol." + part.Key : null,
                ChaptersLabel(part.Select(item => item[1])) }.OfType<string>()))) : null;
        if (assigned.Count > 0)
        {
            volume = packVolumes is [var label] && label.Length > 0 ? label : volume;
            if (assigned.Count == 1) chapter = assigned[0][1];
            else if (volume is null || chapter is not null)
                chapter = string.Join("+", assigned.Select(item => item[1]).Distinct());
        }
        var volumeLabel = pack is not null ? string.Join('+', packVolumes.Where(item => item.Length > 0).Select(item => "Vol." + item))
            : volume is null ? null : $"Vol.{volume}";
        var chapterLabel = oneShot || chapter is null ? null : ChaptersLabel([chapter]);
        var numbering = pack ?? string.Join(' ', new[] { volumeLabel, chapterLabel }.OfType<string>());
        var filename = Token().Replace(pattern, field => field.Groups[1].Value switch
        {
            "group" => Optional(tags.Group, "[", "] "),
            "title" => title,
            "numbering" => Optional(numbering, " - ", ""),
            "volume" => Optional(volumeLabel, " ", ""),
            "chapter" => Optional(chapterLabel, " ", ""),
            "language" => Optional(LanguageName(tags.Language), " (", ")"),
            "edition" => Optional(tags.Edition, " (", ")"),
            "color" => Optional(tags.Color == "unknown" ? null : tags.Color.Replace('-', ' '), " (", ")"),
            "censorship" => Optional(tags.Censorship == "unknown" ? null : tags.Censorship, " (", ")"),
            "year" => Optional(year?.ToString(CultureInfo.InvariantCulture), " (", ")"),
            "original" => Path.GetFileNameWithoutExtension(original),
            _ => "",
        });
        var stem = SafeComponent(filename);
        var extension = Path.GetExtension(original);
        return stem.Length > 0 && Encoding.UTF8.GetByteCount(stem + extension) <= 220 ? $"{folder}/{stem}{extension}" : original;
    }

    private static string ChaptersLabel(IEnumerable<string> items) =>
        string.Join('+', items.Where(item => item.Length > 0).Select(item => char.IsAsciiDigit(item[0]) ? "Ch." + item : item));

    private static string Optional(string? value, string before, string after) =>
        value is null || (value = SafeComponent(value)).Length == 0 ? "" : before + value + after;

    private static string? LanguageName(string? code)
    {
        if (code is null) return null;
        try
        {
            var culture = CultureInfo.GetCultureInfo(code);
            return culture.ThreeLetterISOLanguageName == "ivl" ? code : culture.EnglishName;
        }
        catch (CultureNotFoundException) { return code; }
    }

    private static string SafeTitle(string input)
    {
        var title = string.Concat(input.EnumerateRunes().Take(75).Select(character => character.ToString()));
        return SafeComponent(title);
    }

    private static string SafeComponent(string input)
    {
        var result = new StringBuilder();
        foreach (var character in input.EnumerateRunes())
        {
            if (Rune.IsControl(character) || character.IsAscii && InvalidNameCharacters.Contains((char)character.Value))
                result.Append(' ');
            else
                result.Append(character.ToString());
        }
        var safe = string.Join(' ', result.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', ' ');
        // Device names form reserved path components on Windows, even when followed by a dot.
        var stem = safe.Split('.', 2)[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && "0123456789¹²³".Contains(stem[3]))
            safe = "_" + safe;
        return safe.StartsWith(".manga-organizer-", StringComparison.OrdinalIgnoreCase) ? "_" + safe : safe;
    }

    [GeneratedRegex(@"{([a-z]+)}", RegexOptions.CultureInvariant)]
    private static partial Regex Token();
}
