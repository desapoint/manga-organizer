using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace MangaOrganizer.Server;

internal sealed record DeletionRequest(string? Scope, string?[]? Ids, string? Revision = null, string? SeriesKey = null);

internal static class DeletionEndpoints
{
    public static void MapDeletion(this RouteGroupBuilder operations)
    {
        var deletion = operations.MapGroup("/deletion/{root:guid}");
        deletion.MapPost("/preview", async (Guid root, DeletionRequest request, ManagedFileOperations manager,
            HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context) || !TrySelection(request, out var ids))
                return Results.BadRequest();
            try
            {
                return Results.Ok(manager.PreviewDeletion(root, request.Scope!, ids));
            }
            catch (Exception error) when (error is FileOperationException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                return Failure(error);
            }
        }).WithMetadata(new RequestSizeLimitAttribute(512 * 1024));
        deletion.MapPost("/apply", async (Guid root, DeletionRequest request, ManagedFileOperations manager,
            HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context) || !TrySelection(request, out var ids) ||
                request.Revision is not { Length: 64 } revision || !revision.All(char.IsAsciiHexDigit))
                return Results.BadRequest();
            try
            {
                return Results.Ok(await manager.Delete(root, request.Scope!, ids, revision, context.RequestAborted));
            }
            catch (Exception error) when (error is FileOperationException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                return Failure(error);
            }
        }).WithMetadata(new RequestSizeLimitAttribute(512 * 1024));
    }

    private static bool TrySelection(DeletionRequest request, out string[] ids)
    {
        ids = [];
        if (request.Scope is "library-volumes" or "library-chapters")
        {
            if (request.SeriesKey is not { } series || !LibraryEndpoints.IsSeriesKey(series)
                || request.Ids is not { Length: >= 1 and <= 5000 } labels) return false;
            var normalized = new HashSet<string>(StringComparer.Ordinal);
            foreach (var label in labels)
            {
                if (label is null) return false;
                if (request.Scope == "library-volumes")
                {
                    if (!BookNumbers.IsNumber(label)) return false;
                    normalized.Add(BookNumbers.Canonical(label));
                }
                else
                {
                    var parts = label.Split(':', 2);
                    if (parts.Length != 2 || parts[0].Length != 0 && !BookNumbers.IsNumber(parts[0]) ||
                        !BookNumbers.IsChapter(parts[1])) return false;
                    normalized.Add((parts[0].Length == 0 ? "" : BookNumbers.Canonical(parts[0])) + ":" + BookNumbers.ChapterLabel(parts[1]));
                }
            }
            ids = [series.ToLowerInvariant(), .. normalized.Order(StringComparer.Ordinal)];
            return true;
        }
        if (request.Scope is not ("library-series" or "import-series" or "import-files") ||
            request.Ids is not { Length: >= 1 and <= 5000 } submitted || request.Scope == "library-series" && submitted.Length != 1)
            return false;
        var length = request.Scope == "import-files" ? 32 : 64;
        if (submitted.Any(id => id?.Length != length || !id.All(char.IsAsciiHexDigit))) return false;
        ids = submitted.Select(id => id!.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal).ToArray();
        return ids.Length == submitted.Length;
    }

    private static IResult Failure(Exception error) => Results.Conflict(new
    {
        message = error is FileOperationException operation ? operation.Message : "The selected folder or files could not be verified.",
    });
}
