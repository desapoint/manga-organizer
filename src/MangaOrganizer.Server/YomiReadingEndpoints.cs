namespace MangaOrganizer.Server;

internal static class YomiReadingEndpoints
{
    private sealed record ReadingItem(string ContentId, string Title, string? Volume, string? Chapter, string? FirstChapter);

    public static void MapYomiReading(this RouteGroupBuilder api, Guid serverId)
    {
        var reading = api.MapGroup("/yomi/v1").RequireAuthorization();
        reading.MapGet("", () => Results.Ok(new { id = serverId }));

        reading.MapGet("/series", (int? offset, int? limit, string? search, LibraryStore store) =>
        {
            var filters = SeriesFilters.FromInput(search, false, [], []);
            if (filters is null || !LibraryEndpoints.IsValidPage(offset, limit)) return Results.BadRequest();
            var page = store.ReadSeries(null, offset ?? 0, limit ?? 50, filters, view: "library");
            return Results.Ok(new { page.Total, Items = page.Items.Select(item => new
            {
                item.RootId, item.Key, item.Title, item.HasCover,
            }) });
        });

        reading.MapGet("/series/{root:guid}/{key}", (Guid root, string key, LibraryStore store, CancellationToken cancellation) =>
        {
            if (!LibraryEndpoints.IsSeriesKey(key)) return Results.NotFound();
            var series = store.ReadSeries(root, 0, 1, new("", false, [], []), seriesKey: key.ToLowerInvariant(),
                view: "library").Items.FirstOrDefault();
            if (series is null) return Results.NotFound();
            var chapters = ReadItems(store, root, series.Key, cancellation)
                .Select(item => new { item.ContentId, item.Title, item.Chapter });
            return Results.Ok(new { series.Title, series.HasCover, Chapters = chapters });
        });

        reading.MapGet("/series/{root:guid}/{key}/cover", (Guid root, string key, LibraryStore store, HttpContext context) =>
        {
            if (!LibraryEndpoints.IsSeriesKey(key) || store.FindPublishedSeries(root, key.ToLowerInvariant()) is not { } location)
                return Results.NotFound();
            return LibraryEndpoints.CoverResult(context, store.ReadCover(location.RootId, location.SeriesKey, localOnly: true)?.Data);
        });

        reading.MapGet("/chapters/{root:guid}/{contentId}", (Guid root, string contentId, BookReader books, CancellationToken cancellation) =>
        {
            if (!ReaderEndpoints.TryContentId(contentId, out var content)) return Results.NotFound();
            return books.Open(content, cancellation, publishedRoot: root) is { } book
                ? Results.Ok(new { PageCount = book.Pages.Count }) : ReaderEndpoints.Unavailable();
        });

        reading.MapGet("/chapters/{root:guid}/{contentId}/pages/{index:int}", (Guid root, string contentId, int index,
            BookReader books, HttpContext context, CancellationToken cancellation) =>
        {
            if (!ReaderEndpoints.TryContentId(contentId, out var content) || index < 0) return Results.NotFound();
            if (books.Open(content, cancellation, publishedRoot: root) is not { } book) return ReaderEndpoints.Unavailable();
            if (index >= book.Pages.Count) return Results.NotFound();
            return books.Page(content, book.Pages[index], cancellation, publishedRoot: root) is { } page
                ? ReaderEndpoints.PageResult(context, page) : ReaderEndpoints.Unavailable();
        });
    }

    private static IReadOnlyList<ReadingItem> ReadItems(LibraryStore store, Guid root, string key, CancellationToken cancellation)
    {
        const int pageSize = 500;
        var items = new Dictionary<string, ReadingItem>(StringComparer.Ordinal);
        for (var offset = 0; ; offset += pageSize)
        {
            cancellation.ThrowIfCancellationRequested();
            var page = store.ReadFiles(root, offset, pageSize, key, "", null, "library", includeCoverage: true);
            foreach (var file in page.Items)
            {
                if (file.ContentId is null || file.Extension is not ("cbz" or "zip" or "cbr" or "rar") || file.PageCount == 0) continue;
                var chapters = file.Coverage?.Chapters ?? [];
                var volume = file.Coverage?.Volume ?? file.Volume;
                var name = Path.GetFileNameWithoutExtension(file.RelativePath);
                var title = file.Coverage?.MultipleVolumes == true ? name
                    : chapters is [var chapter] ? volume is null ? $"Chapter {chapter}" : $"Vol. {volume}, Chapter {chapter}"
                    : volume is not null ? $"Volume {volume}"
                    : chapters.Length != 0 ? $"Chapters {string.Join(", ", chapters)}" : name;
                items.TryAdd(file.ContentId, new(file.ContentId, title == name ? name : $"{title} · {name}", volume,
                    chapters is [var single] ? single : null,
                    chapters.OrderBy(BookNumbers.SortKey, StringComparer.Ordinal).FirstOrDefault()));
            }
            if (page.Items.Count < pageSize || offset + page.Items.Count >= page.Total) break;
        }

        // Mihon expects newest items first. Whole volumes remain a single readable archive.
        var volumeOrder = items.Values.All(item => item.Volume is not null);
        return items.Values.OrderByDescending(item => volumeOrder && item.Volume is { } volume ? BookNumbers.SortKey(volume) : "", StringComparer.Ordinal)
            .ThenByDescending(item => item.FirstChapter is not null)
            .ThenByDescending(item => (item.FirstChapter ?? item.Volume) is { } label ? BookNumbers.SortKey(label) : "", StringComparer.Ordinal)
            .ThenByDescending(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.ContentId, StringComparer.Ordinal)
            .ToList();
    }
}
