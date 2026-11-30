using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace MangaOrganizer.Server;

internal static class ManagedTrashEndpoints
{
    public static void MapManagedTrash(this RouteGroupBuilder operations)
    {
        var trash = operations.MapGroup("/trash");
        trash.MapGet("", (int? offset, int? limit, LibraryStore store) => LibraryEndpoints.IsValidPage(offset, limit)
            ? Results.Ok(store.ReadManagedTrash(offset ?? 0, limit ?? 50)) : Results.BadRequest());
        trash.MapPut("/{id:guid}", async (Guid id, TrashSettings settings, LibraryStore store, HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context) || settings.Revision < 0 || settings.RetentionDays is < 0 or > 3650
                || settings.Protected is null && settings.RetentionDays is null) return Results.BadRequest();
            return store.UpdateManagedTrash(id, settings) ? Results.NoContent()
                : Results.Conflict(new { message = "The trash entry changed. Refresh the list and try again." });
        }).WithMetadata(new RequestSizeLimitAttribute(4096));
        trash.MapPost("/restore", async (BatchApplyRequest request, LibraryStore store, ManagedFileOperations manager,
            HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context) ||
                request.Ids is not { Length: > 0 and <= ManagedFileOperations.MaxBatchItems } ids ||
                ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Length) return Results.BadRequest();
            var results = new List<BatchApplyItem>(ids.Length);
            foreach (var id in ids)
            {
                context.RequestAborted.ThrowIfCancellationRequested();
                if (!store.IsManagedTrash(id))
                {
                    results.Add(new(id, null, "This operation has no managed trash entry."));
                    continue;
                }
                try
                {
                    var result = await manager.Run(id, restore: true, context.RequestAborted);
                    results.Add(new(id, result, result is null ? "The operation is unavailable." : null));
                }
                catch (FileOperationException error)
                {
                    results.Add(new(id, null, error.Message));
                }
            }
            return Results.Ok(results);
        }).WithMetadata(new RequestSizeLimitAttribute(8192));
    }
}
