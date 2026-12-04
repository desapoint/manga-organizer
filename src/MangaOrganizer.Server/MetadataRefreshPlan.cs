using System.Text.Json;

namespace MangaOrganizer.Server;

internal sealed record MetadataRefreshField(string Field, string? Before, string? After, bool Manual);

internal static class MetadataRefreshPlan
{
    public static SeriesMetadata Build(SeriesMetadata current, SeriesMetadata provider, bool replace)
    {
        string? Text(string? old, string? fresh) => !string.IsNullOrWhiteSpace(fresh) && (replace || string.IsNullOrWhiteSpace(old)) ? fresh : old;
        int? Number(int? old, int? fresh) => fresh.HasValue && (replace || !old.HasValue) ? fresh : old;
        T[] Items<T>(T[] old, T[] fresh) => fresh.Length > 0 && (replace || old.Length == 0) ? fresh : old;

        var old = current.ProviderDetails;
        var fresh = provider.ProviderDetails!;
        var oldCredits = old?.Credits ?? [];
        var credits = Items(oldCredits, fresh.Credits);
        if (!replace && oldCredits.Length > 0)
            credits = credits.Concat(CreatorCredits(fresh.Credits, current.Author is null, current.Artist is null)).Distinct().ToArray();
        else if (replace && fresh.Credits.Length > 0)
            credits = credits.Concat(CreatorCredits(oldCredits, provider.Author is null, provider.Artist is null)).Distinct().ToArray();

        var coverUrl = Text(old?.CoverUrl, fresh.CoverUrl);
        var coverLarge = old?.CoverUrl != coverUrl && !string.IsNullOrWhiteSpace(coverUrl)
            ? fresh.CoverLargeUrl : Text(old?.CoverLargeUrl, fresh.CoverLargeUrl);
        var details = new AniListDetails(coverUrl, Text(old?.Format, fresh.Format),
            Text(old?.CountryOfOrigin, fresh.CountryOfOrigin), Number(old?.StartYear, fresh.StartYear),
            Number(old?.EndYear, fresh.EndYear), Items(old?.Genres ?? [], fresh.Genres), Items(old?.Tags ?? [], fresh.Tags),
            credits, coverLarge);
        var title = Text(current.Title, provider.Title)!;
        var alternates = Items(current.AlternateTitles, provider.AlternateTitles)
            .Where(value => !string.Equals(value, title, StringComparison.OrdinalIgnoreCase)).ToArray();
        var replaceSummary = !string.IsNullOrWhiteSpace(provider.Summary) && (replace || string.IsNullOrWhiteSpace(current.Summary));
        return current with
        {
            Title = title,
            Kind = replace && fresh.Tags.Length > 0 ? provider.Kind : current.Kind,
            AlternateTitle = alternates.FirstOrDefault(),
            AlternateTitles = alternates,
            Summary = replaceSummary ? provider.Summary : current.Summary,
            SummaryMarkup = replaceSummary ? provider.SummaryMarkup : current.SummaryMarkup,
            TotalChapters = Number(current.TotalChapters, provider.TotalChapters),
            TotalVolumes = Number(current.TotalVolumes, provider.TotalVolumes),
            Status = Text(current.Status, provider.Status),
            ProviderDetails = details,
            ManualTags = replace && fresh.Tags.Length > 0 && !fresh.Tags.SequenceEqual(current.Tags) ? null : current.ManualTags,
            ManualAuthor = replace && provider.Author is not null && provider.Author != current.Author ? null : current.ManualAuthor,
            ManualArtist = replace && provider.Artist is not null && provider.Artist != current.Artist ? null : current.ManualArtist,
        };
    }

    private static IEnumerable<AniListCredit> CreatorCredits(AniListCredit[] credits, bool includeAuthors, bool includeArtists)
    {
        if (!includeAuthors && !includeArtists) yield break;
        foreach (var credit in credits)
        {
            var author = SeriesMetadata.IsAuthor(credit);
            var artist = SeriesMetadata.IsArtist(credit);
            if (!(author && includeAuthors || artist && includeArtists)) continue;
            yield return author && artist && includeAuthors != includeArtists
                ? credit with { Role = includeAuthors ? "Story" : "Art" } : credit;
        }
    }

    public static MetadataRefreshField[] Compare(SeriesMetadata before, SeriesMetadata after)
    {
        var fields = new List<MetadataRefreshField>();
        void Field(string label, string? old, string? value, bool manual = false)
        {
            if (old != value) fields.Add(new(label, Shorten(old), Shorten(value), manual));
        }
        var old = before.ProviderDetails;
        var fresh = after.ProviderDetails!;
        Field("Title", before.Title, after.Title);
        Field("Alternate titles", List(before.AlternateTitles), List(after.AlternateTitles));
        Field("Publication type", before.Kind, after.Kind);
        Field("Synopsis", before.Summary, after.Summary);
        if (before.Summary == after.Summary && before.SummaryMarkup != after.SummaryMarkup)
            fields.Add(new("Synopsis formatting", null, null, false));
        Field("Status", before.Status, after.Status);
        Field("Chapters", before.TotalChapters?.ToString(), after.TotalChapters?.ToString());
        Field("Volumes", before.TotalVolumes?.ToString(), after.TotalVolumes?.ToString());
        Field("Author", before.Author, after.Author, before.ManualAuthor is not null);
        Field("Artist", before.Artist, after.Artist, before.ManualArtist is not null);
        Field("Format", old?.Format, fresh.Format);
        Field("Country of origin", old?.CountryOfOrigin, fresh.CountryOfOrigin);
        Field("Start year", old?.StartYear?.ToString(), fresh.StartYear?.ToString());
        Field("End year", old?.EndYear?.ToString(), fresh.EndYear?.ToString());
        Field("Genres", List(old?.Genres ?? []), List(fresh.Genres));
        Field("Tags", List(before.Tags.Select(Tag)), List(after.Tags.Select(Tag)), before.ManualTags is not null);
        Field("Credits", List((old?.Credits ?? []).Select(Credit)), List(fresh.Credits.Select(Credit)));
        if (old?.CoverUrl != fresh.CoverUrl || old?.CoverLargeUrl != fresh.CoverLargeUrl)
            fields.Add(new("Provider artwork", null, null, false));
        if (fields.Count == 0 && !JsonSerializer.Serialize(before).Equals(JsonSerializer.Serialize(after), StringComparison.Ordinal))
            fields.Add(new("Provider details", null, null, false));
        return fields.ToArray();
    }

    private static string Tag(SeriesTag tag) => tag.Spoiler ? tag.Name + " (spoiler)" : tag.Name;
    private static string Credit(AniListCredit credit) => credit.Role is { } role ? $"{credit.Name} ({role})" : credit.Name;
    private static string? List(IEnumerable<string> items) => string.Join(", ", items) is { Length: > 0 } value ? value : null;
    private static string? Shorten(string? value) => value is { Length: > 160 } ? value[..157] + "…" : value;
}
