using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MangaOrganizer.Server;

internal sealed record ReleaseObservation(string Field, string Value, string Source,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Marker = null);

internal static partial class ReleaseEvidence
{
    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["english"] = "en", ["eng"] = "en",
        ["french"] = "fr", ["français"] = "fr", ["fre"] = "fr", ["fra"] = "fr",
        ["japanese"] = "ja", ["jpn"] = "ja", ["jp"] = "ja", ["日本語"] = "ja",
        ["spanish"] = "es", ["español"] = "es", ["spa"] = "es",
        ["german"] = "de", ["deutsch"] = "de", ["ger"] = "de", ["deu"] = "de",
        ["italian"] = "it", ["italiano"] = "it", ["ita"] = "it",
        ["portuguese"] = "pt", ["português"] = "pt", ["por"] = "pt", ["brazilian portuguese"] = "pt-br", ["ptbr"] = "pt-br",
        ["korean"] = "ko", ["kor"] = "ko", ["한국어"] = "ko",
        ["chinese"] = "zh", ["chi"] = "zh", ["zho"] = "zh",
        ["chs"] = "zh-hans", ["simplified chinese"] = "zh-hans", ["简体中文"] = "zh-hans",
        ["cht"] = "zh-hant", ["traditional chinese"] = "zh-hant", ["繁體中文"] = "zh-hant",
        ["russian"] = "ru", ["rus"] = "ru", ["polish"] = "pl", ["pol"] = "pl",
        ["indonesian"] = "id", ["thai"] = "th", ["vietnamese"] = "vi",
        ["turkish"] = "tr", ["ukrainian"] = "uk", ["arabic"] = "ar", ["dutch"] = "nl",
    };
    private static readonly HashSet<string> LanguageCodes = new(Languages.Values, StringComparer.OrdinalIgnoreCase);

    public static ReleaseObservation[] Read(string path, ArchiveEvidence? archive, Func<string, bool>? isReviewedGroup = null)
    {
        var findings = new List<ReleaseObservation>();
        void Add(string field, string? value, string source, string? marker = null)
        {
            if (value is { Length: > 0 and <= 120 } && !value.Any(char.IsControl))
                findings.Add(new(field, value, source, marker));
        }

        var filename = Path.GetFileNameWithoutExtension(path).Normalize(NormalizationForm.FormKC);
        Match? previous = null;
        foreach (Match match in Annotation().Matches(filename))
        {
            var label = match.Groups["label"].Value.Trim();
            var matched = ReadTag(label, label) || ReadCompoundTag(label);
            var end = previous is null ? 0 : previous.Index + previous.Length;
            if (!matched && previous is not null && Edition(ReleaseLabel(previous.Groups["label"].Value)) == "Digital" &&
                filename.AsSpan(end, match.Index - end).Trim().IsEmpty && IsCredit(label) && isReviewedGroup?.Invoke(label) == true)
            {
                Add("group", label, "Filename", label);
            }
            previous = match;
        }
        if (NumberedGroupPrefix().Match(filename) is { Success: true } prefix && findings.Any(item => item.Field == "language") &&
            !findings.Any(item => item.Field == "group"))
        {
            var credit = prefix.Groups[1].Value.Trim();
            if (Language(ReleaseLabel(credit)) is null && IsCredit(credit) && isReviewedGroup?.Invoke(credit) == true)
                Add("group", credit, "Filename", credit);
        }

        foreach (var directory in path.Split('/').SkipLast(1))
        {
            var marker = directory.Normalize(NormalizationForm.FormKC).Trim();
            if (Annotation().Match(marker) is { Success: true } tag && tag.Length == marker.Length)
            {
                var label = tag.Groups["label"].Value.Trim();
                if (!ReadTag(label, marker, "Folder")) ReadCompoundTag(label, "Folder", marker);
            }
            else if (FolderLabel().Match(marker) is { Success: true } folder)
            {
                ReadTag(folder.Groups["label"].Value, marker, "Folder", folder.Groups["field"].Value.ToLowerInvariant());
            }
            else if (FolderGroup().IsMatch(marker))
            {
                ReadTag(marker, marker, "Folder");
            }
        }

        foreach (var field in archive?.ComicInfo ?? [])
        {
            var value = field.Value.Trim();
            switch (field.Label)
            {
                case "Language":
                    var code = value.ToLowerInvariant().Replace('_', '-');
                    Add("language", Language(code) ?? (code != "raw" && LanguageCode().IsMatch(code) ? code : null), "ComicInfo");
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

        bool ReadCompoundTag(string label, string source = "Filename", string? marker = null)
        {
            var parts = Compound().Split(label);
            if (parts.Length < 2) return false;

            var start = findings.Count;
            if (!parts.All(part => ReadTag(part, marker ?? label, source) || part.Equals("raw", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("mtl", StringComparison.OrdinalIgnoreCase)))
            {
                findings.RemoveRange(start, findings.Count - start);
            }
            return findings.Count > start;
        }

        bool ReadTag(string label, string marker, string source = "Filename", string? onlyField = null)
        {
            void AddTag(string field, string? value)
            {
                if (onlyField is null || onlyField == field) Add(field, value, source, marker);
            }

            var count = findings.Count;
            var key = ReleaseLabel(label);
            AddTag("language", Language(key));
            AddTag("edition", Edition(key));
            AddTag("color", key switch
            {
                "color" or "colour" or "full color" or "full colour" or "colorized" or "colourized"
                    or "digital color" or "digital colour" => "full-color",
                "black and white" or "black & white" or "b&w" or "b/w" or "grayscale" => "black-and-white",
                "partial color" or "partial colour" or "partially colored" => "partial",
                _ => null
            });
            AddTag("censorship", key switch
            {
                "censored" or "censored version" or "mosaic censored" or "修正版" or "有碼" or "有码" => "censored",
                "uncensored" or "uncensored version" or "decensored" or "ai decensored" or "decensor"
                    or "uncen" or "無修正" or "無修正版" or "无码" or "無碼" => "uncensored",
                "mixed censorship" or "partially censored" => "mixed",
                _ => null,
            });
            if (Group().Match(label.Trim()) is { Success: true } group)
            {
                var credit = group.Groups[1].Value.Trim();
                if (IsCredit(credit, declared: true)) AddTag("group", credit);
            }
            else if (source == "Filename" && count == findings.Count && NamedCredit().IsMatch(label.Trim()) && IsCredit(label))
            {
                AddTag("group", label.Trim());
            }
            return count != findings.Count;
        }
    }

    private static string ReleaseLabel(string label) =>
        TagQualifier().Replace(Whitespace().Replace(label.Trim(), " "), "").ToLowerInvariant();

    private static string? Language(string label)
    {
        var code = label.Replace('_', '-');
        return Languages.GetValueOrDefault(label) ??
            (LanguageCodes.Contains(code) || RegionalLanguage().IsMatch(code) &&
                LanguageCodes.Contains(code[..code.IndexOf('-')]) ? code : null);
    }

    private static bool IsCredit(string label, bool declared = false) =>
        label.Length is > 0 and <= 120 && label.Any(char.IsLetter) && !NonCredit().IsMatch(label) &&
        (declared || !Publisher().IsMatch(label) && !label.Contains('('));

    private static string? Edition(string value) => value.ToLowerInvariant() switch
    {
        "digital" or "digital edition" or "dl version" or "digital color" or "digital colour" => "Digital",
        "print" or "print scan" or "print edition" => "Print",
        "deluxe" or "deluxe edition" => "Deluxe",
        "omnibus" or "omnibus edition" => "Omnibus",
        "tankoubon" or "tankōbon" => "Tankōbon",
        _ => null,
    };

    [GeneratedRegex(@"\[(?<label>[^\[\]]{1,120})\]|\((?<label>[^()]{1,120})\)|\{(?<label>[^{}]{1,120})\}|【(?<label>[^【】]{1,120})】", RegexOptions.CultureInvariant)]
    private static partial Regex Annotation();
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
    [GeneratedRegex(@"\s+(?:v\d+(?:\.\d+)*|mtl|translated)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TagQualifier();
    [GeneratedRegex(@"\s*[+/;,|&]\s*", RegexOptions.CultureInvariant)]
    private static partial Regex Compound();
    [GeneratedRegex(@"^(?:release group|scanlation group|scanlations?|group|scan)(?:\s*[:=-]\s*|\s+)(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Group();
    [GeneratedRegex(@"^[a-z]{2,3}-(?:[a-z]{2,4}|[0-9]{3})(?:-[a-z]{2})?$", RegexOptions.CultureInvariant)]
    private static partial Regex RegionalLanguage();
    [GeneratedRegex(@"^[a-z]{2,3}(?:-[a-z0-9]{2,8})*$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguageCode();
    [GeneratedRegex(@"^\[([^\[\]]{1,60})\]\s+.+\s+-\s+(?:Vol|Ch)\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberedGroupPrefix();
    [GeneratedRegex(@"\p{L}.*(?:scans|scanlations|fansubs|translations)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedCredit();
    [GeneratedRegex(@"^(?:no (?:group|scans|scanlation)|unknown|anonymous|uncredited|raw|mtl|official|unofficial|translated|variant\s+\d+|v\d+(?:\.\d+)*|x\d+|\d+(?:[xp]\d*)?|\d+\s*dpi)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NonCredit();
    [GeneratedRegex(@"\b(?:comics|publishing|press|books)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Publisher();
    [GeneratedRegex(@"^(?<field>language|censorship|color|edition)\s+-\s+(?<label>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FolderLabel();
    [GeneratedRegex(@"^(?:release group|scanlation group)\s+-\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FolderGroup();
}
