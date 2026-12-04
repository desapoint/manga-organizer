using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace MangaOrganizer.Server;

internal static class ReaderEndpoints
{
    internal sealed record SeriesPreferenceChange([property: JsonRequired] ReaderSettings? Settings);
    internal sealed record SeriesProfileChange(string? Profile, ReaderSettings? Settings = null);

    public static void MapReader(this RouteGroupBuilder api)
    {
        var reader = api.MapGroup("/reader").RequireAuthorization();

        reader.MapGet("/resume", (HttpContext context, LibraryStore store) =>
        {
            if (!TryOwner(context, out var owner)) return Results.Unauthorized();
            return store.ReadResume(owner) is { } resume ? Results.Ok(resume) : Results.NoContent();
        });

        reader.MapGet("/recent", (HttpContext context, LibraryStore store) =>
            TryOwner(context, out var owner) ? Results.Ok(store.ReadRecentReads(owner)) : Results.Unauthorized());

        reader.MapGet("/preferences", (HttpContext context, LibraryStore store) => TryOwner(context, out var owner)
            ? Results.Ok(new { Defaults = store.ReadReaderDefaults(owner) }) : Results.Unauthorized());

        reader.MapPut("/preferences", async (ReaderSettings settings, HttpContext context, IAntiforgery antiforgery, LibraryStore store) =>
        {
            if (!TryOwner(context, out var owner)) return Results.Unauthorized();
            if (!await antiforgery.IsRequestValidAsync(context) || !settings.IsValid()) return Results.BadRequest();
            store.SaveReaderDefaults(owner, settings);
            return Results.NoContent();
        }).WithMetadata(new RequestSizeLimitAttribute(4096));

        reader.MapGet("/profiles", (HttpContext context, LibraryStore store) => TryOwner(context, out var owner)
            ? Results.Ok(store.ReadReaderProfiles(owner)) : Results.Unauthorized());

        reader.MapPut("/profiles/{profile}", async (string profile, SeriesPreferenceChange change, HttpContext context,
            IAntiforgery antiforgery, LibraryStore store) =>
        {
            if (!TryOwner(context, out var owner)) return Results.Unauthorized();
            if (!await antiforgery.IsRequestValidAsync(context) || !ReaderProfiles.IsNamed(profile)
                || change.Settings is { } settings && !settings.IsValid()) return Results.BadRequest();
            store.SaveNamedReaderProfile(owner, profile, change.Settings);
            return Results.NoContent();
        }).WithMetadata(new RequestSizeLimitAttribute(4096));

        reader.MapGet("/{contentId}", (string contentId, string? file, Guid? root, string? series, bool? preview, HttpContext context,
            LibraryStore store, BookReader books, ReaderProfileDetector detector, CancellationToken cancellationToken) =>
        {
            if (!TryOwner(context, out var owner)) return Results.Unauthorized();
            if (!TryContentId(contentId, out var content)) return Results.NotFound();
            if (books.Open(content, cancellationToken, file, root, series) is not { } book) return Unavailable();
            var workKey = preview == true ? null : store.PublishedReaderDetectionKey(book.Source);
            if (workKey is not null) detector.Check(workKey, cancellationToken);

            return Results.Ok(new
            {
                book.Title,
                PageCount = book.Pages.Count,
                PageSizes = book.Pages.Select(page => new { page.Width, page.Height }),
                Progress = store.ReadProgress(owner, content),
                Series = store.ReadReaderSeries(book.Source, content),
                Preferences = store.ReadReaderPreferences(owner, book.Source),
                CanSaveProfile = workKey is not null,
                File = new
                {
                    Id = book.Source.FileId,
                    book.Source.RootId,
                    book.Source.SeriesKey,
                    book.Source.RootPath,
                    book.Source.RelativePath,
                    book.Source.Size,
                    book.Source.ModifiedAt,
                    Format = Path.GetExtension(book.Title).TrimStart('.').ToUpperInvariant(),
                    Sha256 = Convert.ToHexStringLower(book.Source.Hash),
                },
            });
        });

        reader.MapPut("/{contentId}/preferences", async (string contentId, string? file, Guid? root, string? series,
            SeriesPreferenceChange change, HttpContext context, IAntiforgery antiforgery, LibraryStore store, BookReader books,
            CancellationToken cancellationToken) =>
        {
            if (!TryOwner(context, out var owner)) return Results.Unauthorized();
            if (!await antiforgery.IsRequestValidAsync(context) || change.Settings is { } settings && !settings.IsValid())
                return Results.BadRequest();
            if (!TryContentId(contentId, out var content)) return Results.NotFound();
            if (books.Open(content, cancellationToken, file, root, series) is not { } book) return Unavailable();
            if (file is not null && !string.Equals(file, book.Source.FileId, StringComparison.OrdinalIgnoreCase)
                || root is not null && root != book.Source.RootId
                || series is not null && !string.Equals(series, book.Source.SeriesKey, StringComparison.OrdinalIgnoreCase)) return Unavailable();
            return Results.Ok(store.SaveSeriesReaderPreferences(owner, book.Source, change.Settings));
        }).WithMetadata(new RequestSizeLimitAttribute(4096));

        reader.MapGet("/{contentId}/releases", (string contentId, string? file, Guid? root, string? series, string? volume,
            string? chapter, bool? preview, HttpContext context, LibraryStore store, BookReader books, CancellationToken cancellationToken) =>
        {
            if (!TryOwner(context, out var owner)) return Results.Unauthorized();
            if (!TryContentId(contentId, out var content)) return Results.NotFound();
            if (volume is not null && !BookNumbers.IsNumber(volume) || chapter is not null && !BookNumbers.IsChapter(chapter))
                return Results.BadRequest();
            if (books.Open(content, cancellationToken, file, root, series) is not { } book) return Unavailable();
            return Results.Ok(store.ReadReaderReleases(book.Source, content, owner,
                volume is null ? null : BookNumbers.Canonical(volume), chapter is null ? null : BookNumbers.ChapterLabel(chapter), preview != true));
        });

        reader.MapGet("/{contentId}/next", (string contentId, string? file, Guid? root, string? series, bool? preview,
            HttpContext context, LibraryStore store, BookReader books, CancellationToken cancellationToken) =>
        {
            if (!TryOwner(context, out var owner)) return Results.Unauthorized();
            if (!TryContentId(contentId, out var content)) return Results.NotFound();
            if (books.Open(content, cancellationToken, file, root, series) is not { } book) return Unavailable();

            foreach (var candidate in store.ReadContinuations(book.Source, content, owner, published: preview != true))
            {
                var next = books.Open(candidate.ContentId, cancellationToken, candidate.FileId, candidate.RootId, candidate.SeriesKey);
                if (next?.Source.FileId == candidate.FileId) return Results.Ok(candidate);
            }
            return Results.NoContent();
        });

        reader.MapGet("/{contentId}/ending", (string contentId, string? file, Guid? root, string? series, bool? preview,
            HttpContext context, LibraryStore store, BookReader books, CancellationToken cancellationToken) =>
        {
            if (!TryOwner(context, out var owner)) return Results.Unauthorized();
            if (!TryContentId(contentId, out var content)) return Results.NotFound();
            if (books.Open(content, cancellationToken, file, root, series) is not { } book) return Unavailable();
            var source = book.Source;
            return Results.Ok(store.ReadReaderEnding(source.RootId, source.SeriesKey, source.FileId, content, owner, preview != true,
                candidate => books.Open(candidate.ContentId, cancellationToken, candidate.FileId, candidate.RootId, candidate.SeriesKey)
                    ?.Source.FileId == candidate.FileId));
        });

        reader.MapGet("/{contentId}/pages/{index:int}", (string contentId, int index, HttpContext context, BookReader books,
            CancellationToken cancellationToken) =>
        {
            if (!TryContentId(contentId, out var content)) return Results.NotFound();
            if (books.Open(content, cancellationToken) is not { } book) return Unavailable();
            if (index < 0 || index >= book.Pages.Count) return Results.NotFound();
            if (books.Page(content, book.Pages[index], cancellationToken) is not { } page) return Unavailable();

            return PageResult(context, page);
        });

        reader.MapPut("/{contentId}/progress", async (string contentId, ReadingChange change, HttpContext context, IAntiforgery antiforgery,
            LibraryStore store, BookReader books, CancellationToken cancellationToken) =>
        {
            if (!TryOwner(context, out var owner)) return Results.Unauthorized();
            if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
            if (!TryContentId(contentId, out var content)) return Results.NotFound();
            if (change.UpdateId == Guid.Empty || change.BaseRevision < 0 || change.PageIndex < 0 || change.ScrollOffset is < 0 or > 1000)
                return Results.BadRequest();
            if (books.Open(content, cancellationToken) is not { } book) return Unavailable();
            if (change.PageIndex >= book.Pages.Count) return Results.BadRequest();
            if (change.FinishBoundary && (change.Completed != true || change.PageIndex != book.Pages.Count - 1)) return Results.BadRequest();
            if (books.Page(content, book.Pages[change.PageIndex], cancellationToken) is null) return Unavailable();

            var result = store.SaveProgress(owner, content, change, book.Pages.Count);
            return result.Conflict ? Results.Conflict(result.Progress) : Results.Ok(result.Progress);
        }).WithMetadata(new RequestSizeLimitAttribute(4096));
    }

    public static void MapSeriesReaderProfiles(this RouteGroupBuilder library)
    {
        var series = library.MapGroup("/{root:guid}/series/{seriesKey}/reader-profile");
        series.MapGet("", (Guid root, string seriesKey, LibraryStore store, HttpContext context) =>
        {
            if (!TryOwner(context, out var owner)) return Results.Unauthorized();
            if (!LibraryEndpoints.IsSeriesKey(seriesKey)) return Results.BadRequest();
            return store.ReadSeriesReaderProfile(root, seriesKey.ToLowerInvariant(), owner) is { } profile
                ? Results.Ok(profile) : Results.NotFound();
        });
        series.MapPut("", async (Guid root, string seriesKey, SeriesProfileChange change, LibraryStore store,
            HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!TryOwner(context, out var owner)) return Results.Unauthorized();
            if (!await antiforgery.IsRequestValidAsync(context) || !LibraryEndpoints.IsSeriesKey(seriesKey)
                || (change.Profile == "custom" ? change.Settings?.IsValid() != true :
                    change.Settings is not null || change.Profile is not ("automatic" or "default") && !ReaderProfiles.IsNamed(change.Profile)))
                return Results.BadRequest();
            return store.SaveSeriesReaderProfile(root, seriesKey.ToLowerInvariant(), owner, change.Profile!, change.Settings) is { } preferences
                ? Results.Ok(preferences) : Results.NotFound();
        }).WithMetadata(new RequestSizeLimitAttribute(4096));
    }

    internal static bool TryOwner(HttpContext context, out Guid owner) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out owner);

    internal static IResult PageResult(HttpContext context, RasterImage page)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        if (page.MediaType != JpegXl.MediaType) return Results.File(page.Bytes, page.MediaType);
        var jpeg = JpegXl.ToJpeg(page);
        return jpeg is null ? Results.NotFound() : Results.File(jpeg, "image/jpeg");
    }

    internal static bool TryContentId(string value, out string content)
    {
        content = value.ToLowerInvariant();
        return value.Length == 32 && value.All(char.IsAsciiHexDigit);
    }

    internal static IResult Unavailable() => Results.Json(new
    {
        message = "This file is unavailable, changed, or has no supported image pages. Check the file and rescan its folder.",
    }, statusCode: StatusCodes.Status422UnprocessableEntity);
}
