using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace MangaOrganizer.Server;

internal sealed record IntakeNamingChange(string? Pattern);
internal sealed record IntakeRulesChange(IntakeRule?[]? Rules);

internal static class IntakeNamingEndpoints
{
    public static void MapIntakeNaming(this RouteGroupBuilder library)
    {
        var naming = library.MapGroup("/{id:guid}/intake-naming");
        library.MapGet("/{id:guid}/intake-rules", (Guid id, LibraryStore store) =>
            store.ReadIntakeNaming(id) is null ? Results.NotFound() : Results.Ok(store.ReadIntakeRules(id)));
        library.MapPut("/{id:guid}/intake-rules", async (Guid id, IntakeRulesChange change, LibraryStore store,
            HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context) || change.Rules is not { Length: <= 20 } rules ||
                rules.Any(rule => rule is null || rule.Field is not ("language" or "edition" or "series" or "tag") ||
                    string.IsNullOrWhiteSpace(rule.Value) || rule.Value.Length > 300 || rule.Value.Any(char.IsControl)
                    || rule.Destination == Guid.Empty))
                return Results.BadRequest(new { message = "Enter a value and target Library folder for each routing rule." });
            try
            {
                return store.SaveIntakeRules(id, rules.Select(rule => rule! with { Value = rule!.Value.Trim() }).ToArray())
                    ? Results.NoContent() : Results.NotFound();
            }
            catch (ArgumentException error) { return Results.BadRequest(new { message = error.Message }); }
            catch (LibraryFolderBusyException error) { return Results.Conflict(new { message = error.Message }); }
        }).WithMetadata(new RequestSizeLimitAttribute(32 * 1024));
        naming.MapGet("", (Guid id, LibraryStore store) => store.ReadIntakeNaming(id) is { } pattern
            ? Results.Ok(new { pattern, defaultPattern = IntakeNaming.DefaultPattern, example = IntakeNaming.Example(pattern) })
            : Results.NotFound());
        naming.MapGet("/preview", (Guid id, string? pattern, LibraryStore store) =>
            store.ReadIntakeNaming(id) is null ? Results.NotFound()
            : IntakeNaming.ValidPattern(pattern) ? Results.Ok(new { example = IntakeNaming.Example(pattern!) }) : InvalidPattern());
        naming.MapPut("", async (Guid id, IntakeNamingChange change, LibraryStore store, HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
            if (!IntakeNaming.ValidPattern(change.Pattern)) return InvalidPattern();
            try
            {
                return store.SaveIntakeNaming(id, change.Pattern!) ? Results.NoContent() : Results.NotFound();
            }
            catch (LibraryFolderBusyException error)
            {
                return Results.Conflict(new { message = error.Message });
            }
        }).WithMetadata(new RequestSizeLimitAttribute(4096));
    }

    private static IResult InvalidPattern() => Results.BadRequest(new
    {
        message = "Use available fields and include Series title or Original filename. Enter a filename without a folder or extension."
    });
}
