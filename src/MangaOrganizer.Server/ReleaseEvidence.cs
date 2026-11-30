using System.Text.RegularExpressions;

namespace MangaOrganizer.Server;

internal sealed record ReleaseObservation(string Field, string Value, string Source);

internal static partial class ReleaseEvidence
{
    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["english"] = "en", ["french"] = "fr", ["japanese"] = "ja", ["spanish"] = "es",
        ["german"] = "de", ["italian"] = "it", ["portuguese"] = "pt", ["brazilian portuguese"] = "pt-br",
        ["korean"] = "ko", ["chinese"] = "zh", ["russian"] = "ru", ["polish"] = "pl", ["raw"] = "",
    };

    public static ReleaseObservation[] Read(string path, ArchiveEvidence? archive)
    {
        var findings = new List<ReleaseObservation>();
        void Add(string field, string? value, string source)
        {
            if (value is { Length: > 0 and <= 120 } && !value.Any(char.IsControl))
                findings.Add(new(field, value, source));
        }

        var filename = Path.GetFileNameWithoutExtension(path);
        foreach (Match match in Annotation().Matches(filename))
        {
            var label = match.Groups[1].Value.Trim();
            var key = label.ToLowerInvariant();
            var language = Languages.GetValueOrDefault(key) ??
                (Languages.ContainsValue(key) || RegionalLanguage().IsMatch(key) ? key : null);
            Add("language", language, "Filename");
            Add("edition", Edition(label), "Filename");
            Add("color", key switch
            {
                "color" or "colour" or "full color" or "colorized" => "full-color",
                "black and white" or "black & white" or "b&w" => "black-and-white",
                "partial color" => "partial",
                _ => null
            }, "Filename");
            Add("censorship", key is "censored" or "uncensored" ? key : null, "Filename");
            Add("group", Group().Match(label) is { Success: true } group ? group.Groups[1].Value.Trim() : null, "Filename");
        }
        if (NumberedGroupPrefix().Match(filename) is { Success: true } prefix && findings.Any(item => item.Field == "language"))
            Add("group", prefix.Groups[1].Value.Trim(), "Filename");
        if (DigitalGroupSuffix().Match(filename) is { Success: true } suffix)
        {
            var candidate = suffix.Groups[1].Value.Trim();
            if (!Languages.ContainsKey(candidate) && !Languages.ContainsValue(candidate.ToLowerInvariant()) &&
                !RegionalLanguage().IsMatch(candidate.ToLowerInvariant()) && Edition(candidate) is null)
                Add("group", candidate, "Filename");
        }

        foreach (var field in archive?.ComicInfo ?? [])
        {
            var value = field.Value.Trim();
            switch (field.Label)
            {
                case "Language":
                    var code = value.ToLowerInvariant().Replace('_', '-');
                    Add("language", Languages.GetValueOrDefault(code) ?? (LanguageCode().IsMatch(code) ? code : null), "ComicInfo");
                    break;
                case "Edition format":
                    Add("edition", Edition(value), "ComicInfo");
                    break;
                case "Release group":
                    Add("group", value, "ComicInfo");
                    break;
                case "Scan information":
                    Add("group", Group().Match(value) is { Success: true } group ? group.Groups[1].Value.Trim() : null, "ComicInfo");
                    break;
            }
        }
        return findings.Distinct().ToArray();
    }

    private static string? Edition(string value) => value.ToLowerInvariant() switch
    {
        "digital" or "dl version" => "Digital",
        "print" or "print scan" => "Print",
        "deluxe" or "deluxe edition" => "Deluxe",
        "omnibus" or "omnibus edition" => "Omnibus",
        _ => null,
    };

    [GeneratedRegex(@"[\[(]([^\[\]()]{1,120})[\])]", RegexOptions.CultureInvariant)]
    private static partial Regex Annotation();
    [GeneratedRegex(@"^(?:release group|scanlation group|scanlations?|group|scan)(?:\s*[:=-]\s*|\s+)(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Group();
    [GeneratedRegex(@"^[a-z]{2,3}-[a-z]{2,4}(?:-[a-z]{2})?$", RegexOptions.CultureInvariant)]
    private static partial Regex RegionalLanguage();
    [GeneratedRegex(@"^[a-z]{2,3}(?:-[a-z0-9]{2,8})*$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguageCode();
    [GeneratedRegex(@"^\[([^\[\]]{1,60})\]\s+.+\s+-\s+(?:Vol|Ch)\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberedGroupPrefix();
    [GeneratedRegex(@"\(Digital\)\s*\(([\p{L}\p{N}_. -]{1,60})\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DigitalGroupSuffix();
}
