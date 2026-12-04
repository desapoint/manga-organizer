using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace MangaOrganizer.Server;

internal sealed record MetadataRefreshRequest(string? Mode, string?[]? SeriesKeys);

internal static class MetadataRefreshEndpoints
{
    public static void MapMetadataRefresh(this RouteGroupBuilder library)
    {
        var refresh = library.MapGroup("/{root:guid}/metadata-refresh");
        refresh.MapGet("", (Guid root, HttpContext context, LibraryMetadataRefresh batches) =>
        {
            if (!ReaderEndpoints.TryOwner(context, out var owner)) return Results.Unauthorized();
            context.Response.Headers.CacheControl = "no-store";
            return batches.Read(owner, root) is { } status ? Results.Ok(status) : Results.NoContent();
        });
        refresh.MapPost("", async (Guid root, MetadataRefreshRequest request, HttpContext context,
            IAntiforgery antiforgery, LibraryStore store, LibraryMetadataRefresh batches) =>
        {
            if (!ReaderEndpoints.TryOwner(context, out var owner)) return Results.Unauthorized();
            if (!await antiforgery.IsRequestValidAsync(context) || request.Mode is not ("missing" or "all") ||
                !LibraryEndpoints.TrySeriesKeys(request.SeriesKeys, out var keys)) return Results.BadRequest();
            if (!store.TryGetRoot(root, out _)) return Results.NotFound();
            return batches.Start(owner, root, request.Mode, keys) is { } status ? Results.Accepted(value: status) :
                Results.Conflict(new { message = "A metadata update is already running for this folder." });
        }).WithMetadata(new RequestSizeLimitAttribute(512 * 1024));
        refresh.MapPost("/{id:guid}/apply", async (Guid root, Guid id, HttpContext context, IAntiforgery antiforgery, LibraryMetadataRefresh batches) =>
        {
            if (!ReaderEndpoints.TryOwner(context, out var owner)) return Results.Unauthorized();
            if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
            return batches.Apply(owner, root, id) is { } status ? Results.Accepted(value: status) :
                Results.Conflict(new { message = "This metadata preview is no longer available. Prepare another preview." });
        });
    }
}
