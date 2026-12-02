using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MangaOrganizer.Server;

internal sealed record IntakeNamingBlock(string? Field, string? Text = null, string? Prefix = null, string? Suffix = null,
    string? VolumeLabel = null, string? ChapterLabel = null, int VolumePadding = 0, int ChapterPadding = 0);
internal sealed record IntakeNamingPreview(string Example, string ExampleWithoutOptionalFields);

internal static partial class IntakeNaming
{
    public const string DefaultPattern = "{group}{title}{numbering}{language}";
    private const string BlockPatternPrefix = "blocks:";
    private const string InvalidNameCharacters = "<>:\"/\\|?*";
    private static readonly Dictionary<string, IntakeNamingBlock> FieldDefaults = new IntakeNamingBlock[]
    {
        new("group", Prefix: "[", Suffix: "] "), new("title"),
        new("numbering", Prefix: " - ", VolumeLabel: "Vol.", ChapterLabel: "Ch."),
        new("volume", Prefix: " ", VolumeLabel: "Vol."), new("chapter", Prefix: " ", ChapterLabel: "Ch."),
        new("language", Prefix: " (", Suffix: ")"), new("edition", Prefix: " (", Suffix: ")"),
        new("color", Prefix: " (", Suffix: ")"), new("censorship", Prefix: " (", Suffix: ")"),
        new("year", Prefix: " (", Suffix: ")"), new("original")
    }.ToDictionary(block => block.Field!, StringComparer.Ordinal);

    public static IReadOnlyList<IntakeNamingBlock> Fields { get; } = [.. FieldDefaults.Values];
    public static IReadOnlyList<IntakeNamingBlock> DefaultBlocks { get; } = FromPattern(DefaultPattern);

    public static bool ValidPattern(string? pattern) =>
        pattern is { Length: > 0 and <= 300 } && ValidText(pattern, 300) &&
        !Token().Replace(pattern, "").Any(character => character is '{' or '}') &&
        Token().Matches(pattern).All(token => FieldDefaults.ContainsKey(token.Groups[1].Value)) &&
        (pattern.Contains("{title}", StringComparison.Ordinal) || pattern.Contains("{original}", StringComparison.Ordinal));

    public static bool ValidBlocks(IntakeNamingBlock?[]? blocks) =>
        blocks is { Length: > 0 and <= 100 } && blocks.All(ValidBlock) &&
        blocks.Any(block => block?.Field is "title" or "original");

    private static bool ValidBlock(IntakeNamingBlock? block)
    {
        if (block is null) return false;
        var volume = block.Field is "numbering" or "volume";
        var chapter = block.Field is "numbering" or "chapter";
        return (block.Field is null ? block.Text is not null : FieldDefaults.ContainsKey(block.Field) && block.Text is null) &&
            ValidText(block.Text, 300) && ValidText(block.Prefix, 32) && ValidText(block.Suffix, 32) &&
            (block.Field is not null || (block.Prefix is null && block.Suffix is null)) &&
            (volume ? ValidText(block.VolumeLabel, 16) && block.VolumePadding is >= 0 and <= 8 : block.VolumeLabel is null && block.VolumePadding == 0) &&
            (chapter ? ValidText(block.ChapterLabel, 16) && block.ChapterPadding is >= 0 and <= 8 : block.ChapterLabel is null && block.ChapterPadding == 0);
    }

    private static bool ValidText(string? text, int maxLength) => text is null ||
        (text.Length <= maxLength && !text.Any(character => char.IsControl(character) || InvalidNameCharacters.Contains(character)));

    public static string EncodeBlocks(IntakeNamingBlock?[] blocks) =>
        BlockPatternPrefix + JsonSerializer.Serialize(blocks, JsonSerializerOptions.Web);

    public static IReadOnlyList<IntakeNamingBlock> ReadBlocks(string pattern)
    {
        if (ValidPattern(pattern)) return FromPattern(pattern);
        if (pattern.StartsWith(BlockPatternPrefix, StringComparison.Ordinal))
        {
            try
            {
                var blocks = JsonSerializer.Deserialize<IntakeNamingBlock[]>(pattern.AsSpan(BlockPatternPrefix.Length), JsonSerializerOptions.Web);
                if (ValidBlocks(blocks)) return blocks!;
            }
            catch (JsonException) { }
        }
        return DefaultBlocks;
    }

    private static IReadOnlyList<IntakeNamingBlock> FromPattern(string pattern)
    {
        var blocks = new List<IntakeNamingBlock>();
        var position = 0;
        foreach (Match token in Token().Matches(pattern))
        {
            if (token.Index > position) blocks.Add(new(null, Text: pattern[position..token.Index]));
            blocks.Add(FieldDefaults[token.Groups[1].Value]);
            position = token.Index + token.Length;
        }
        if (position < pattern.Length) blocks.Add(new(null, Text: pattern[position..]));
        return blocks;
    }

    public static IntakeNamingPreview Examples(IReadOnlyList<IntakeNamingBlock> blocks) => new(
        PathFor("Northbound v03.cbz", "Northbound", 2024, "3", "24", [], false,
            blocks, new("en", "full-color", "uncensored", "Digital", "Blue Harbor", 1)),
        PathFor("Northbound.cbz", "Northbound", null, null, null, [], true,
            blocks, new(null, "unknown", "unknown", null, null, 0)));

    public static string PathFor(string original, string title, int? year, string? volume, string? chapter,
        IReadOnlyList<string[]> assigned, bool oneShot, IReadOnlyList<IntakeNamingBlock> blocks, ReleaseTags tags)
    {
        title = SafeTitle(title);
        if (title.Length == 0) return original;
        var folder = year is > 0 ? $"{title} ({year})" : title;
        var assignedVolumes = assigned.GroupBy(item => item[0]).ToArray();
        if (assigned.Count > 0)
        {
            if (assignedVolumes is [var onlyVolume] && onlyVolume.Key.Length > 0) volume = onlyVolume.Key;
            if (assigned.Count == 1) chapter = assigned[0][1];
            else if (volume is null || chapter is not null)
                chapter = string.Join("+", assigned.Select(item => item[1]).Distinct());
        }
        var originalStem = Path.GetFileNameWithoutExtension(original);
        var filename = string.Concat(blocks.Select(Render));
        var stem = SafeComponent(filename);
        var extension = Path.GetExtension(original);
        return stem.Length > 0 && Encoding.UTF8.GetByteCount(stem + extension) <= 220 ? $"{folder}/{stem}{extension}" : original;

        string Render(IntakeNamingBlock block)
        {
            if (block.Field is null) return block.Text ?? "";
            // Legacy patterns sanitize an unwrapped original stem together with its surrounding text.
            if (block.Field == "original" && string.IsNullOrEmpty(block.Prefix) && string.IsNullOrEmpty(block.Suffix))
                return originalStem;
            var value = block.Field switch
            {
                "group" => tags.Group,
                "title" => title,
                "numbering" => assignedVolumes.Length > 1
                    ? string.Join(" + ", assignedVolumes.Select(part => string.Join(' ',
                        new[] { VolumeLabel(part.Key, block), ChaptersLabel(part.Select(item => item[1]), block) }.Where(HasValue))))
                    : string.Join(' ', new[] { VolumeLabel(volume, block), Chapter(block) }.Where(HasValue)),
                "volume" => assignedVolumes.Length > 1
                    ? string.Join('+', assignedVolumes.Select(part => VolumeLabel(part.Key, block)).Where(HasValue))
                    : VolumeLabel(volume, block),
                "chapter" => Chapter(block),
                "language" => LanguageName(tags.Language),
                "edition" => tags.Edition,
                "color" => tags.Color == "unknown" ? null : tags.Color.Replace('-', ' '),
                "censorship" => tags.Censorship == "unknown" ? null : tags.Censorship,
                "year" => year?.ToString(CultureInfo.InvariantCulture),
                "original" => originalStem,
                _ => null,
            };
            return value is null || (value = SafeComponent(value)).Length == 0 ? "" : block.Prefix + value + block.Suffix;
        }

        string? Chapter(IntakeNamingBlock block) =>
            oneShot || chapter is null ? null : ChaptersLabel([chapter], block);
    }

    private static bool HasValue(string? value) => !string.IsNullOrEmpty(value);

    private static string? VolumeLabel(string? value, IntakeNamingBlock block) =>
        string.IsNullOrEmpty(value) ? null : (block.VolumeLabel ?? "") + Pad(value, block.VolumePadding);

    private static string ChaptersLabel(IEnumerable<string> items, IntakeNamingBlock block) =>
        string.Join('+', items.Where(item => item.Length > 0)
            .Select(item => char.IsAsciiDigit(item[0]) ? (block.ChapterLabel ?? "") + Pad(item, block.ChapterPadding) : item));

    private static string Pad(string value, int width) => width == 0 ? value : LeadingNumber().Replace(value,
        match => match.Groups[1].Value + match.Groups[2].Value.PadLeft(width, '0'));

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

    [GeneratedRegex(@"(^|[+\-])([0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingNumber();
}
